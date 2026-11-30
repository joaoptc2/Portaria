using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Portaria.Portal.Contracts;
using Portaria.Portal.Data;
using Portaria.Portal.Domain;
using WebPush;
using DbPushSubscription = Portaria.Portal.Domain.PushSubscription;

namespace Portaria.Portal.Realtime;

/// <summary>Para quem vai o push de um evento.</summary>
public enum PushAudience
{
    None,
    /// <summary>Usuários do consultório (ex.: portaria pediu liberação).</summary>
    Office,
    /// <summary>Usuários da portaria (ex.: consultório respondeu).</summary>
    Portaria,
    Both,
}

/// <param name="Urgent">Push com prioridade alta: o celular entrega na hora mesmo em economia de bateria.</param>
public sealed record PushNotice(Guid OfficeId, PushAudience Audience, string Title, string Body, string Tag, bool RequireInteraction, bool Urgent = false);

/// <summary>
/// Entrega eventos ao app: SignalR para quem está com a tela aberta e Web Push (fila em segundo
/// plano) para quem está com o app fechado/minimizado. O push nunca atrasa a resposta da API.
/// </summary>
public sealed class Notifier(IHubContext<ChatHub> hub, Channel<PushNotice> pushQueue)
{
    private IClientProxy Audience(Guid officeId) =>
        hub.Clients.Groups(ChatEvents.PortariaGroup, ChatEvents.OfficeGroup(officeId));

    public Task MessageAsync(MessageDto message) =>
        Audience(message.OfficeId).SendAsync(ChatEvents.Message, message);

    public Task RequestAsync(AccessRequestDto request) =>
        Audience(request.OfficeId).SendAsync(ChatEvents.Request, request);

    public Task BridgeStatusAsync(bool connected) =>
        hub.Clients.Group(ChatEvents.PortariaGroup).SendAsync(ChatEvents.Bridge, new { connected });

    public void Push(PushNotice notice)
    {
        if (notice.Audience != PushAudience.None)
            pushQueue.Writer.TryWrite(notice);
    }
}

/// <summary>Chaves VAPID: geradas na primeira execução e guardadas no banco.</summary>
public sealed class VapidKeys(IServiceScopeFactory scopes, IOptions<PushOptions> options)
{
    private VapidDetails? _cached;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<VapidDetails> GetAsync(CancellationToken ct = default)
    {
        if (_cached is not null) return _cached;
        await _gate.WaitAsync(ct);
        try
        {
            if (_cached is not null) return _cached;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
            var pub = await db.Settings.FindAsync(["vapid.public"], ct);
            var priv = await db.Settings.FindAsync(["vapid.private"], ct);
            if (pub is null || priv is null)
            {
                var keys = VapidHelper.GenerateVapidKeys();
                pub = new SystemSetting { Key = "vapid.public", Value = keys.PublicKey };
                priv = new SystemSetting { Key = "vapid.private", Value = keys.PrivateKey };
                db.Settings.AddRange(pub, priv);
                await db.SaveChangesAsync(ct);
            }
            return _cached = new VapidDetails(options.Value.Subject, pub.Value, priv.Value);
        }
        finally { _gate.Release(); }
    }
}

public sealed class PushSender(
    Channel<PushNotice> queue, IServiceScopeFactory scopes, VapidKeys vapid, ILogger<PushSender> logger) : BackgroundService
{
    private readonly WebPushClient _client = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var notice in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try { await SendAsync(notice, stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Falha ao enviar push \"{Title}\".", notice.Title);
            }
        }
    }

    private async Task SendAsync(PushNotice notice, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();

        var users = db.Users.Where(u => u.Active);
        users = notice.Audience switch
        {
            PushAudience.Office => users.Where(u => u.OfficeId == notice.OfficeId),
            PushAudience.Portaria => users.Where(u => u.Role == UserRole.Portaria || u.Role == UserRole.Admin),
            _ => users.Where(u => u.OfficeId == notice.OfficeId || u.Role == UserRole.Portaria || u.Role == UserRole.Admin),
        };
        var userIds = await users.Select(u => u.Id).ToListAsync(ct);
        var subs = await db.PushSubscriptions.Where(s => userIds.Contains(s.UserId)).ToListAsync(ct);
        if (subs.Count == 0) return;

        await DeliverAsync(db, subs, new
        {
            title = notice.Title,
            body = notice.Body,
            tag = notice.Tag,
            requireInteraction = notice.RequireInteraction,
            url = $"/?office={notice.OfficeId}",
        }, notice.Urgent, ct);
    }

    /// <summary>"Testar notificação": envia aos aparelhos do próprio usuário e diz o que aconteceu.</summary>
    public async Task<PushTestResult> SendTestAsync(Guid userId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
        var subs = await db.PushSubscriptions.Where(s => s.UserId == userId).ToListAsync(ct);
        if (subs.Count == 0)
            return new PushTestResult(0, 0, ["Nenhum aparelho com alertas ativados para este usuário. Toque em \"Ativar alertas\"."]);
        return await DeliverAsync(db, subs, new
        {
            title = "Teste de notificação",
            body = "Se você está vendo isto, os alertas estão funcionando neste aparelho.",
            tag = "teste",
            requireInteraction = false,
            url = "/",
        }, urgent: true, ct);
    }

    private async Task<PushTestResult> DeliverAsync(PortalDbContext db, List<DbPushSubscription> subs, object message, bool urgent, CancellationToken ct)
    {
        var details = await vapid.GetAsync(ct);
        var payload = JsonSerializer.Serialize(message, Json);
        var options = new Dictionary<string, object>
        {
            ["vapidDetails"] = details,
            // Urgency: high = o celular entrega na hora, mesmo em economia de bateria (Android/Doze).
            ["headers"] = new Dictionary<string, object> { ["Urgency"] = urgent ? "high" : "normal" },
        };

        var gone = new List<DbPushSubscription>();
        var errors = new List<string>();
        var sent = 0;
        foreach (var sub in subs)
        {
            try
            {
                await _client.SendNotificationAsync(new WebPush.PushSubscription(sub.Endpoint, sub.P256dh, sub.Auth), payload, options, ct);
                sent++;
            }
            catch (WebPushException ex) when ((int)ex.StatusCode is 404 or 410)
            {
                gone.Add(sub); // navegador desinstalou/negou: a inscrição não existe mais
                errors.Add("Um aparelho não aceita mais alertas (inscrição vencida) e foi removido. Ative de novo nele.");
            }
            catch (WebPushException ex)
            {
                var host = Uri.TryCreate(sub.Endpoint, UriKind.Absolute, out var u) ? u.Host : "?";
                var hint = host.Contains("apple") && (int)ex.StatusCode == 403
                    ? " No iPhone isso costuma ser Push:Subject inválido (use um e-mail real, ex.: mailto:ti@seupredio.com.br)."
                    : "";
                logger.LogWarning("Push recusado por {Host}: {Status} {Message}.{Hint}", host, (int)ex.StatusCode, ex.Message, hint);
                errors.Add($"{host} recusou o envio ({(int)ex.StatusCode}).{hint}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Push falhou para {Endpoint}.", sub.Endpoint);
                errors.Add("Falha de rede ao enviar o alerta.");
            }
        }
        if (gone.Count > 0)
        {
            db.PushSubscriptions.RemoveRange(gone);
            await db.SaveChangesAsync(ct);
        }
        return new PushTestResult(subs.Count, sent, errors.Distinct().ToList());
    }
}

public sealed record PushTestResult(int Devices, int Sent, IReadOnlyList<string> Problems);
