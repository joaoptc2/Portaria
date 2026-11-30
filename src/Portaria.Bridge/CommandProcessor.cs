using Microsoft.Extensions.Options;
using Portaria.Shared;

namespace Portaria.Bridge;

/// <summary>
/// Executa a fila local contra o AcessoFacial:
/// <list type="bullet">
/// <item>Cadastro: na hora certa (início do pré-cadastro menos a antecedência), envia a face às
/// leitoras certas para a regra do consultório e acompanha até confirmarem.</item>
/// <item>Passagens: ao ENTRAR, a face sai das leitoras de entrada (não entra de novo); na regra 2
/// só volta às de saída quando o consultório libera. Ao SAIR, a face é removida de todas.</item>
/// <item>Cancelamento: remove das leitoras (ou só descarta, se ainda não tinha ido).</item>
/// </list>
/// Erros de rede/servidor fora do ar são repetidos com espera crescente; recusa do AcessoFacial
/// (ex.: foto inválida) é falha definitiva e volta ao consultório como aviso.
/// </summary>
public sealed class CommandProcessor(
    LocalStore store,
    IAcessoFacial facial,
    PortalLink portal,
    IOptions<BridgeSettings> bridgeOptions,
    TimeProvider clock,
    ILogger<CommandProcessor> logger) : BackgroundService
{
    private readonly BridgeSettings _o = bridgeOptions.Value;
    private DateTime _lastEntriesCheck = DateTime.MinValue;
    private DateTime _lastPrune = DateTime.MinValue;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _o.PollSeconds)));
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Erro no processamento da fila; continua no próximo ciclo.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Um ciclo completo (público para os testes).</summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        foreach (var item in store.Active())
        {
            ct.ThrowIfCancellationRequested();
            switch (item.Command.Type)
            {
                case BridgeCommandType.RevokeVisitor: await RevokeAsync(item, ct); break;
                case BridgeCommandType.AllowExit: await AllowExitAsync(item, ct); break;
                case BridgeCommandType.RegisterVisitor when item.State == CommandState.Waiting: await RegisterAsync(item, ct); break;
                case BridgeCommandType.RegisterVisitor when item.State == CommandState.Registering: await FollowAsync(item, ct); break;
                case BridgeCommandType.RegisterVisitor when item.State == CommandState.Registered:
                    if (item.ControllersDirty) await ApplyControllersAsync(item, ct);
                    ExpireIfOver(item);
                    break;
            }
        }

        if (Now - _lastEntriesCheck >= TimeSpan.FromSeconds(_o.EntriesPollSeconds))
        {
            _lastEntriesCheck = Now;
            await CheckPassagesAsync(ct);
        }
        if (Now - _lastPrune >= TimeSpan.FromHours(6))
        {
            _lastPrune = Now;
            store.PruneDone(_o.KeepDoneDays);
        }
    }

    /// <summary>Leitoras em que a face deve estar agora, pela regra e pelo que já aconteceu.</summary>
    internal static Guid[] DesiredControllers(StoredCommand item)
    {
        var entry = item.Command.EntryControllerIds ?? [];
        var exit = item.Command.ExitControllerIds ?? [];
        if (item.ExitedAtUtc is not null) return [];
        var exitOpen = item.Command.Rule == AccessRule.SingleUse || item.ExitAllowed;
        if (item.EnteredAtUtc is not null) return exitOpen ? exit : []; // entrou: não entra de novo
        return exitOpen ? [.. entry, .. exit] : entry;
    }

    private async Task RegisterAsync(StoredCommand item, CancellationToken ct)
    {
        var cmd = item.Command;
        if (cmd.ValidUntilUtc <= Now)
        {
            Finish(item, "venceu antes de ser cadastrado");
            return;
        }
        if (item.Photo is null)
        {
            Finish(item, item.LastError ?? "sem foto");
            Report(cmd, BridgeReportKind.Failed, "A foto não chegou ao servidor do prédio. Cadastre de novo com uma foto.");
            return;
        }
        if ((cmd.EntryControllerIds ?? []).Length == 0)
        {
            Finish(item, "sem leitora de entrada");
            Report(cmd, BridgeReportKind.Failed, "Nenhuma leitora de ENTRADA cadastrada. A administração precisa cadastrar as catracas.");
            return;
        }

        var sendAt = cmd.ValidFromUtc.AddMinutes(-_o.LeadTimeMinutes);
        if (Now < sendAt)
        {
            if (item.Attempts == 0 && item.NextAttemptUtc is null)
            {
                item.NextAttemptUtc = sendAt; // marca para relatar "agendado" uma vez só
                store.Update(item);
                Report(cmd, BridgeReportKind.Scheduled, null);
            }
            return;
        }
        if (item.NextAttemptUtc is { } next && Now < next && item.Attempts > 0) return; // em espera após erro

        try
        {
            var remoteId = await facial.CreateVisitorAsync(cmd.VisitorName, cmd.Document, cmd.Notes, cmd.ValidUntilUtc,
                DesiredControllers(item), item.Photo, item.PhotoContentType ?? "image/jpeg", ct);
            item.RemoteVisitorId = remoteId;
            item.State = CommandState.Registering;
            item.RegisteringSinceUtc = Now;
            item.LastEventUtc = Now.AddMinutes(-1); // passagens anteriores ao cadastro não contam
            item.Attempts = 0;
            item.LastError = null;
            store.Update(item);
            Report(cmd, BridgeReportKind.Registering, null);
            logger.LogInformation("{Name} enviado ao servidor facial ({RemoteId}).", cmd.VisitorName, remoteId);
        }
        catch (AcessoFacialRejectedException ex)
        {
            Finish(item, ex.Message);
            Report(cmd, BridgeReportKind.Failed, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Retry(item, ex);
        }
    }

    private async Task FollowAsync(StoredCommand item, CancellationToken ct)
    {
        var cmd = item.Command;
        try
        {
            var status = await facial.GetStatusAsync(item.RemoteVisitorId!.Value, ct);
            switch (status?.Overall)
            {
                case "synced":
                    item.State = CommandState.Registered;
                    item.Photo = null; // já está no servidor facial; não precisa ficar aqui
                    item.PhotoContentType = null;
                    item.LastError = null;
                    store.Update(item);
                    Report(cmd, BridgeReportKind.Registered, null);
                    break;
                case "failed":
                    Finish(item, status.Error);
                    Report(cmd, BridgeReportKind.Failed, Friendly(status.Error));
                    break;
                case "revoked":
                case null:
                    Finish(item, "removido no servidor facial");
                    Report(cmd, BridgeReportKind.Revoked, null);
                    break;
                default:
                    if (!item.SlowWarned && Now - (item.RegisteringSinceUtc ?? Now) > TimeSpan.FromMinutes(_o.SlowSyncWarningMinutes))
                    {
                        // Não é falha: o AcessoFacial continua tentando (leitora offline, por exemplo).
                        item.SlowWarned = true;
                        store.Update(item);
                        Report(cmd, BridgeReportKind.Registering,
                            "A catraca está demorando a confirmar" + (status.Error is { } e ? $": {e}" : "."));
                    }
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Não foi possível consultar o andamento de {Name}: {Reason}", cmd.VisitorName, ex.Message);
        }
    }

    /// <summary>
    /// Olha as passagens de quem está cadastrado. Entrada → tira das leitoras de entrada.
    /// Saída → remove a face de todas e encerra.
    /// </summary>
    private async Task CheckPassagesAsync(CancellationToken ct)
    {
        var watch = store.Active().Where(c =>
            c.Command.Type == BridgeCommandType.RegisterVisitor &&
            c.State is CommandState.Registered or CommandState.Registering &&
            c.RemoteVisitorId is not null && c.ExitedAtUtc is null);
        foreach (var item in watch)
        {
            try
            {
                var entries = await facial.GetEntriesAsync(item.RemoteVisitorId!.Value, ct);
                var entrySet = (item.Command.EntryControllerIds ?? []).ToHashSet();
                var exitSet = (item.Command.ExitControllerIds ?? []).ToHashSet();
                var fresh = entries
                    .Select(e => e with { TimestampUtc = DateTime.SpecifyKind(e.TimestampUtc, DateTimeKind.Utc) })
                    .Where(e => item.LastEventUtc is null || e.TimestampUtc > item.LastEventUtc)
                    .OrderBy(e => e.TimestampUtc);

                foreach (var e in fresh)
                {
                    item.LastEventUtc = e.TimestampUtc;
                    if (entrySet.Contains(e.ControllerId) && item.EnteredAtUtc is null)
                    {
                        item.EnteredAtUtc = e.TimestampUtc;
                        item.ControllersDirty = true;
                        Report(item.Command, BridgeReportKind.Entered, null, e.TimestampUtc, e.ControllerName, e.ControllerId);
                    }
                    else if (exitSet.Contains(e.ControllerId))
                    {
                        item.ExitedAtUtc = e.TimestampUtc;
                        Report(item.Command, BridgeReportKind.Exited, null, e.TimestampUtc, e.ControllerName, e.ControllerId);
                        break;
                    }
                }
                store.Update(item);

                if (item.ExitedAtUtc is not null) await RemoveAfterExitAsync(item, ct);
                else if (item.ControllersDirty) await ApplyControllersAsync(item, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug("Consulta de passagens falhou para {Name}: {Reason}", item.Command.VisitorName, ex.Message);
            }
        }
    }

    /// <summary>Leva ao AcessoFacial o conjunto de leitoras que a regra pede agora (tenta de novo no próximo ciclo se falhar).</summary>
    private async Task ApplyControllersAsync(StoredCommand item, CancellationToken ct)
    {
        try
        {
            await facial.SetVisitorControllersAsync(item.RemoteVisitorId!.Value, DesiredControllers(item), ct);
            item.ControllersDirty = false;
            store.Update(item);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Não foi possível trocar as leitoras de {Name} ({Reason}); tenta de novo em seguida.", item.Command.VisitorName, ex.Message);
        }
    }

    private async Task RemoveAfterExitAsync(StoredCommand item, CancellationToken ct)
    {
        try
        {
            await facial.RevokeAsync(item.RemoteVisitorId!.Value, ct);
            Finish(item, "saiu");
            logger.LogInformation("{Name} saiu; face removida das leitoras.", item.Command.VisitorName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fica marcado como "saiu"; a remoção é tentada de novo no próximo ciclo.
            item.ControllersDirty = true;
            store.Update(item);
            logger.LogWarning("Falha ao remover {Name} depois da saída ({Reason}); tenta de novo.", item.Command.VisitorName, ex.Message);
        }
    }

    /// <summary>Regra 2: o consultório liberou a saída.</summary>
    private async Task AllowExitAsync(StoredCommand allow, CancellationToken ct)
    {
        var reg = store.ForRequest(allow.Command.AccessRequestId)
            .FirstOrDefault(c => c.Command.Type == BridgeCommandType.RegisterVisitor && c.State != CommandState.Done);
        if (reg is not null && !reg.ExitAllowed)
        {
            reg.ExitAllowed = true;
            reg.ControllersDirty = reg.RemoteVisitorId is not null; // ainda não cadastrado: vai certo no cadastro
            store.Update(reg);
            if (reg.ControllersDirty) await ApplyControllersAsync(reg, ct);
        }
        Finish(allow, null);
    }

    private async Task RevokeAsync(StoredCommand revoke, CancellationToken ct)
    {
        var related = store.ForRequest(revoke.Command.AccessRequestId)
            .Where(c => c.Command.Type == BridgeCommandType.RegisterVisitor && c.State != CommandState.Done)
            .ToList();
        try
        {
            foreach (var reg in related)
            {
                if (reg.RemoteVisitorId is { } remoteId)
                    await facial.RevokeAsync(remoteId, ct);
                Finish(reg, "cancelado pelo Portal");
            }
            Finish(revoke, null);
            Report(revoke.Command, BridgeReportKind.Revoked, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Retry(revoke, ex);
        }
    }

    /// <summary>Depois do fim da validade, o próprio AcessoFacial remove o cadastro (VisitorExpirationJob).</summary>
    private void ExpireIfOver(StoredCommand item)
    {
        if (item.Command.ValidUntilUtc > Now) return;
        item.State = CommandState.Done;
        item.LastError = "venceu";
        store.Update(item);
    }

    // ------------------------------------------------------------------ auxiliares

    private void Finish(StoredCommand item, string? note)
    {
        item.State = CommandState.Done;
        item.Photo = null;
        item.PhotoContentType = null;
        item.ControllersDirty = false;
        item.LastError = note;
        store.Update(item);
    }

    private void Retry(StoredCommand item, Exception ex)
    {
        item.Attempts++;
        var wait = TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(2, Math.Min(item.Attempts, 6))));
        item.NextAttemptUtc = Now + wait;
        item.LastError = ex.Message;
        store.Update(item);
        logger.LogWarning("Servidor facial indisponível para {Name} ({Reason}); nova tentativa em {Wait}s.",
            item.Command.VisitorName, ex.Message, (int)wait.TotalSeconds);
    }

    private void Report(BridgeCommand cmd, BridgeReportKind kind, string? message, DateTime? at = null, string? where = null, Guid? controllerId = null)
    {
        store.EnqueueReport(new BridgeReport(Guid.NewGuid(), cmd.AccessRequestId, kind, message, at ?? Now, where, controllerId));
        portal.Kick();
    }

    /// <summary>Traduz o erro técnico do aparelho para algo que a recepção do consultório entenda.</summary>
    internal static string Friendly(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return "A catraca recusou o cadastro.";
        var e = error.ToLowerInvariant();
        if (e.Contains("sem rosto") || e.Contains("no face") || e.Contains("rosto"))
            return "A catraca não encontrou um rosto na foto. Tire uma foto nova, de frente e com boa luz.";
        if (e.Contains("duplic"))
            return "Esse rosto já está cadastrado na catraca com outro nome. Procure a administração do prédio.";
        return error;
    }
}
