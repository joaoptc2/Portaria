using System.Net;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;
using Portaria.Shared;

namespace Portaria.Bridge;

/// <summary>
/// Conexão de SAÍDA com o Portal (SignalR). Recebe comandos, guarda na fila local (com a foto),
/// confirma o recebimento e entrega os relatórios pendentes. Reconecta para sempre, com espera
/// crescente até 30 s — internet do prédio caindo é rotina, não exceção.
/// </summary>
public sealed class PortalLink : BackgroundService
{
    private readonly BridgeSettings _o;
    private readonly LocalStore _store;
    private readonly HttpClient _http;
    private readonly ILogger<PortalLink> _logger;
    private readonly IAcessoFacial _facial;
    private readonly HubConnection _hub;
    private readonly SemaphoreSlim _flushSignal = new(0);

    public PortalLink(IOptions<BridgeSettings> options, LocalStore store, IHttpClientFactory httpFactory, IAcessoFacial facial,
        ILogger<PortalLink> logger, Func<HttpMessageHandler>? handlerFactory = null)
    {
        _o = options.Value;
        _store = store;
        _logger = logger;
        _facial = facial;
        _http = httpFactory.CreateClient(nameof(PortalLink));
        _http.BaseAddress = new Uri(_o.PortalUrl.TrimEnd('/') + "/");
        _http.DefaultRequestHeaders.Add(BridgeHubRoutes.KeyHeader, _o.ApiKey);

        _hub = new HubConnectionBuilder()
            .WithUrl(new Uri(_http.BaseAddress, BridgeHubRoutes.Path.TrimStart('/')), o =>
            {
                o.Headers[BridgeHubRoutes.KeyHeader] = _o.ApiKey;
                if (handlerFactory is not null)
                {
                    // Testes: servidor em memória (sem WebSocket real).
                    o.HttpMessageHandlerFactory = _ => handlerFactory();
                    o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
                }
            })
            .WithAutomaticReconnect(new ForeverRetry())
            .Build();

        // O tratamento roda fora do laço de recepção do SignalR: esperar uma chamada ao Portal
        // DENTRO do handler travaria o laço (a resposta só seria lida depois do handler terminar).
        _hub.On<BridgeCommand>(BridgeHubRoutes.ReceiveCommand, cmd => { _ = Task.Run(() => OnCommandAsync(cmd)); });

        // Gestão das leitoras pela tela de Catracas do Portal: chamadas com resposta. Não chamam
        // o Portal de volta, então podem rodar direto no handler.
        _hub.On(BridgeRpc.ListTurnstiles, () => Rpc(ct => _facial.ListTurnstilesAsync(ct)));
        _hub.On<SaveTurnstileRequest, RpcResult<RemoteTurnstile>>(BridgeRpc.SaveTurnstile, r => Rpc(ct => _facial.SaveTurnstileAsync(r, ct)));
        _hub.On<Guid, RpcResult<bool>>(BridgeRpc.DeleteTurnstile, id => Rpc(async ct => { await _facial.DeleteTurnstileAsync(id, ct); return true; }));
        _hub.On<Guid, RpcResult<string>>(BridgeRpc.TestTurnstile, id => Rpc(ct => _facial.TestTurnstileAsync(id, ct)));
        _hub.Reconnected += _ => { _logger.LogInformation("Reconectado ao Portal."); Kick(); return Task.CompletedTask; };
        _hub.Reconnecting += ex => { _logger.LogWarning("Conexão com o Portal caiu ({Reason}); reconectando…", ex?.Message); return Task.CompletedTask; };
    }

    public bool Connected => _hub.State == HubConnectionState.Connected;

    /// <summary>Acorda o envio de relatórios (chamado quando um relatório novo entra na fila).</summary>
    public void Kick()
    {
        if (_flushSignal.CurrentCount == 0) _flushSignal.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Primeira conexão: o WithAutomaticReconnect só cobre quedas DEPOIS de conectar.
        var delay = TimeSpan.FromSeconds(2);
        while (!stoppingToken.IsCancellationRequested && _hub.State == HubConnectionState.Disconnected)
        {
            try
            {
                await _hub.StartAsync(stoppingToken);
                _logger.LogInformation("Conectado ao Portal {Url}.", _o.PortalUrl);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("Portal inacessível ({Reason}); nova tentativa em {Delay}s.", ex.Message, delay.TotalSeconds);
                await Task.Delay(delay, stoppingToken);
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
            }
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            if (Connected)
            {
                try { await FlushReportsAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning("Falha ao entregar relatórios ({Reason}); tenta de novo em seguida.", ex.Message);
                }
            }
            try { await _flushSignal.WaitAsync(TimeSpan.FromSeconds(10), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await _hub.DisposeAsync();
    }

    private async Task FlushReportsAsync(CancellationToken ct)
    {
        foreach (var report in _store.PendingReports())
        {
            await _hub.InvokeAsync(BridgeHubRoutes.Report, report, ct);
            _store.RemoveReport(report.ReportId);
        }
    }

    private async Task<RpcResult<T>> Rpc<T>(Func<CancellationToken, Task<T>> action)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        try { return RpcResult<T>.Success(await action(cts.Token)); }
        catch (AcessoFacialRejectedException ex) { return RpcResult<T>.Fail(ex.Message); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Chamada de gestão das leitoras falhou.");
            return RpcResult<T>.Fail("O servidor facial (AcessoFacial) não respondeu: " + ex.Message);
        }
    }

    internal async Task OnCommandAsync(BridgeCommand command)
    {
        try
        {
            if (!_store.Exists(command.CommandId))
            {
                var stored = new StoredCommand { Command = command, State = CommandState.Waiting };
                if (command.Type == BridgeCommandType.RegisterVisitor && command.HasPhoto)
                {
                    // Baixa a foto AGORA: no horário do pré-cadastro pode não haver internet.
                    using var response = await _http.GetAsync(BridgeHttpRoutes.Photo(command.AccessRequestId).TrimStart('/'));
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        stored.LastError = "foto indisponível no Portal";
                    else
                    {
                        response.EnsureSuccessStatusCode(); // falha de rede: sem Ack, o Portal reenvia
                        stored.Photo = await response.Content.ReadAsByteArrayAsync();
                        stored.PhotoContentType = response.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
                    }
                }
                _store.Insert(stored);
                _logger.LogInformation("Comando {Type} recebido para {Name}.", command.Type, command.VisitorName);
            }
            await _hub.SendAsync(BridgeHubRoutes.AckCommand, command.CommandId);
        }
        catch (Exception ex)
        {
            // Sem Ack: o Portal reenvia em 1 min.
            _logger.LogWarning(ex, "Não foi possível guardar o comando {CommandId}.", command.CommandId);
        }
    }

    private sealed class ForeverRetry : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext ctx) =>
            TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, Math.Min(ctx.PreviousRetryCount, 5))));
    }
}
