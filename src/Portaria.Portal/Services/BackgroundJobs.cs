using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Portaria.Portal.Data;
using Portaria.Portal.Realtime;
using Portaria.Shared;

namespace Portaria.Portal.Services;

/// <summary>
/// Entrega a caixa de saída à Ponte. Acorda quando alguém chama <see cref="Kick"/> (novo comando,
/// Ponte reconectou) ou a cada 30 s; reenvia o que não teve confirmação em 1 min. A Ponte
/// deduplica pelo CommandId, então reenviar é sempre seguro.
/// </summary>
public sealed class BridgeDispatcher(
    IServiceScopeFactory scopes,
    IHubContext<BridgeHub> hub,
    BridgeConnectionTracker tracker,
    TimeProvider clock,
    ILogger<BridgeDispatcher> logger) : BackgroundService
{
    private readonly SemaphoreSlim _signal = new(0);
    public static readonly TimeSpan ResendAfter = TimeSpan.FromMinutes(1);

    public void Kick()
    {
        if (_signal.CurrentCount == 0) _signal.Release();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await _signal.WaitAsync(TimeSpan.FromSeconds(30), stoppingToken); }
            catch (OperationCanceledException) { break; }

            if (!tracker.Connected) continue;
            try { await DispatchAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falha ao entregar comandos à Ponte; nova tentativa em seguida.");
            }
        }
    }

    internal async Task<int> DispatchAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;
        var resendBefore = now - ResendAfter;

        var pending = await db.Outbox
            .Where(c => c.AckedAtUtc == null && (c.LastSentAtUtc == null || c.LastSentAtUtc < resendBefore))
            .OrderBy(c => c.CreatedAtUtc)
            .Take(50)
            .ToListAsync(ct);
        if (pending.Count == 0) return 0;

        var ids = pending.Select(p => p.AccessRequestId).Distinct().ToList();
        var requests = await db.AccessRequests.Include(r => r.Office).Include(r => r.Person)
            .Where(r => ids.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, ct);
        var turnstiles = await db.Turnstiles.AsNoTracking().ToListAsync(ct);

        var sent = 0;
        foreach (var cmd in pending)
        {
            if (!requests.TryGetValue(cmd.AccessRequestId, out var request))
            {
                db.Outbox.Remove(cmd);
                continue;
            }
            await hub.Clients.Group(BridgeHub.Group)
                .SendAsync(BridgeHubRoutes.ReceiveCommand, AccessRequestService.BuildCommand(cmd, request, turnstiles), ct);
            cmd.LastSentAtUtc = now;
            sent++;
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }
}

/// <summary>A cada minuto: expira pedidos sem resposta e aplica a retenção de fotos.</summary>
public sealed class HousekeepingService(IServiceScopeFactory scopes, ILogger<HousekeepingService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<AccessRequestService>().RunHousekeepingAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Rotina de expiração/retenção falhou; tenta de novo em 1 min.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
