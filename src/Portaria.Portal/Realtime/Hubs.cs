using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Portaria.Portal.Auth;
using Portaria.Portal.Services;
using Portaria.Shared;

namespace Portaria.Portal.Realtime;

/// <summary>Nomes de grupos e eventos do hub do app (portaria e consultórios).</summary>
public static class ChatEvents
{
    public const string Message = "message";
    public const string Request = "request";
    public const string Bridge = "bridge";

    public const string PortariaGroup = "portaria";
    public static string OfficeGroup(Guid officeId) => $"office:{officeId}";
}

/// <summary>
/// Hub do app. Só empurra eventos para o navegador — enviar mensagem, liberar, recusar etc. são
/// chamadas REST comuns (mais fáceis de validar, testar e repetir). O token vai na query
/// (?access_token=), porque WebSocket no navegador não aceita cabeçalho Authorization.
/// </summary>
[Authorize]
public sealed class ChatHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var user = Context.User!;
        if (user.IsPortaria())
            await Groups.AddToGroupAsync(Context.ConnectionId, ChatEvents.PortariaGroup);
        else if (user.OfficeId() is { } officeId)
            await Groups.AddToGroupAsync(Context.ConnectionId, ChatEvents.OfficeGroup(officeId));
        await base.OnConnectedAsync();
    }
}

/// <summary>Quem está conectado do lado do prédio (a Ponte). Uma Ponte por instalação.</summary>
public sealed class BridgeConnectionTracker
{
    private readonly Lock _lock = new();
    private string? _connectionId;

    public DateTime? LastSeenUtc { get; private set; }
    public bool Connected { get { lock (_lock) return _connectionId is not null; } }

    public void Connect(string connectionId)
    {
        lock (_lock) { _connectionId = connectionId; LastSeenUtc = DateTime.UtcNow; }
    }

    /// <returns>true se era a conexão ativa (uma reconexão rápida pode chegar antes do aviso de queda da antiga).</returns>
    public bool Disconnect(string connectionId)
    {
        lock (_lock)
        {
            if (_connectionId != connectionId) return false;
            _connectionId = null;
            LastSeenUtc = DateTime.UtcNow;
            return true;
        }
    }

    public void Touch() => LastSeenUtc = DateTime.UtcNow;
}

/// <summary>Valida a chave da Ponte em tempo constante.</summary>
public static class BridgeKey
{
    public static bool IsValid(string? presented, string configured)
    {
        if (string.IsNullOrEmpty(configured) || string.IsNullOrEmpty(presented)) return false;
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(presented)),
            SHA256.HashData(Encoding.UTF8.GetBytes(configured)));
    }
}

/// <summary>
/// Hub da Ponte. Autenticação pela chave compartilhada no cabeçalho (a Ponte é um serviço .NET,
/// pode mandar cabeçalhos). Conexão sem chave válida é derrubada na hora.
/// </summary>
public sealed class BridgeHub(
    IOptions<BridgeOptions> options,
    BridgeConnectionTracker tracker,
    BridgeDispatcher dispatcher,
    IServiceScopeFactory scopes,
    Notifier notifier,
    ILogger<BridgeHub> logger) : Hub
{
    public const string Group = "bridge";

    public override async Task OnConnectedAsync()
    {
        var key = Context.GetHttpContext()?.Request.Headers[BridgeHubRoutes.KeyHeader].ToString();
        if (!BridgeKey.IsValid(key, options.Value.ApiKey))
        {
            logger.LogWarning("Conexão da Ponte recusada: chave inválida ({Ip}).",
                Context.GetHttpContext()?.Connection.RemoteIpAddress);
            Context.Abort();
            return;
        }

        tracker.Connect(Context.ConnectionId);
        await Groups.AddToGroupAsync(Context.ConnectionId, Group);
        logger.LogInformation("Ponte conectada.");
        await notifier.BridgeStatusAsync(true);
        // Reenvia tudo que ficou pendente enquanto a Ponte estava fora.
        dispatcher.Kick();
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (tracker.Disconnect(Context.ConnectionId))
        {
            logger.LogWarning("Ponte desconectada{Reason}.", exception is null ? "" : $": {exception.Message}");
            await notifier.BridgeStatusAsync(false);
        }
        await base.OnDisconnectedAsync(exception);
    }

    public async Task AckCommand(Guid commandId)
    {
        tracker.Touch();
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AccessRequestService>().AckCommandAsync(commandId);
    }

    public async Task Report(BridgeReport report)
    {
        tracker.Touch();
        using var scope = scopes.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AccessRequestService>().ApplyReportAsync(report);
    }
}
