using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Portaria.Portal.Auth;
using Portaria.Portal.Contracts;
using Portaria.Portal.Data;
using Portaria.Portal.Domain;
using Portaria.Portal.Realtime;
using Portaria.Portal.Services;
using Portaria.Shared;

namespace Portaria.Portal.Endpoints;

public static class Endpoints
{
    public static void MapPortalApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        MapAuth(api);
        MapAdmin(api.MapGroup("/admin").RequireAuthorization(Policies.Admin));
        MapChat(api.MapGroup("").RequireAuthorization());
        MapRequests(api.MapGroup("").RequireAuthorization());
        MapSelfie(api.MapGroup("/selfie").RequireRateLimiting("public"));
        MapPush(api.MapGroup("/push"));
        MapBridge(api.MapGroup("/bridge"));
        PeopleEndpoints.Map(api);
        TurnstileEndpoints.Map(api.MapGroup("/admin/turnstiles").RequireAuthorization(Policies.Admin));
    }

    // ------------------------------------------------------------------ login

    private static void MapAuth(RouteGroupBuilder api)
    {
        api.MapPost("/auth/login", async (LoginRequest req, PortalDbContext db, JwtService jwt, IOptions<PortalOptions> o) =>
        {
            var username = (req.Username ?? "").Trim().ToLowerInvariant();
            var user = await db.Users.Include(u => u.Office)
                .FirstOrDefaultAsync(u => u.Username == username && u.Active);
            if (!Passwords.Verify(user, req.Password ?? ""))
                return Results.Problem("Usuário ou senha incorretos.", statusCode: 401);
            if (user!.Role == UserRole.Consultorio && user.Office is { Active: false })
                return Results.Problem("Este consultório está desativado. Fale com a administração do prédio.", statusCode: 403);
            return Results.Ok(new LoginResponse(jwt.Issue(user), ToMe(user, o.Value)));
        }).RequireRateLimiting("login");

        api.MapGet("/me", async (ClaimsPrincipal p, PortalDbContext db, IOptions<PortalOptions> o) =>
        {
            var user = await db.Users.Include(u => u.Office).FirstAsync(u => u.Id == p.Id());
            return Results.Ok(ToMe(user, o.Value));
        }).RequireAuthorization();

        api.MapPost("/me/password", async (ClaimsPrincipal p, PortalDbContext db, ChangePassword req) =>
        {
            var user = await db.Users.FirstAsync(u => u.Id == p.Id());
            if (!Passwords.Verify(user, req.Current ?? "")) return Results.Problem("Senha atual incorreta.", statusCode: 400);
            if (Passwords.Validate(req.New) is { } err) return Results.Problem(err, statusCode: 400);
            user.PasswordHash = Passwords.Hash(user, req.New!);
            user.SecurityStamp = Guid.NewGuid();
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAuthorization();
    }

    public sealed record ChangePassword(string? Current, string? New);

    private static MeDto ToMe(AppUser u, PortalOptions o) =>
        new(u.Id, u.Username, u.DisplayName, u.Role.ToString(), u.OfficeId, u.Office?.Name, o.BuildingName);

    // ------------------------------------------------------------------ administração

    private static void MapAdmin(RouteGroupBuilder admin)
    {
        admin.MapGet("/offices", async (PortalDbContext db) =>
            Results.Ok((await db.Offices.OrderBy(o => o.Name).ToListAsync()).Select(o => o.ToDto())));

        admin.MapPost("/offices", async (SaveOfficeRequest req, PortalDbContext db) =>
        {
            var office = new Office();
            if (ApplyOffice(office, req) is { } err) return err;
            db.Offices.Add(office);
            await db.SaveChangesAsync();
            return Results.Ok(office.ToDto());
        });

        admin.MapPut("/offices/{id:guid}", async (Guid id, SaveOfficeRequest req, PortalDbContext db) =>
        {
            var office = await db.Offices.FindAsync(id);
            if (office is null) return Results.NotFound();
            if (ApplyOffice(office, req) is { } err) return err;
            await db.SaveChangesAsync();
            return Results.Ok(office.ToDto());
        });

        admin.MapGet("/users", async (PortalDbContext db) =>
            Results.Ok((await db.Users.Include(u => u.Office).OrderBy(u => u.DisplayName).ToListAsync()).Select(u => u.ToDto())));

        admin.MapPost("/users", async (SaveUserRequest req, PortalDbContext db) =>
        {
            if (Passwords.Validate(req.Password) is { } perr) return Results.Problem(perr, statusCode: 400);
            var user = new AppUser();
            if (await ApplyUserAsync(user, req, db) is { } err) return err;
            user.PasswordHash = Passwords.Hash(user, req.Password!);
            db.Users.Add(user);
            await db.SaveChangesAsync();
            await db.Entry(user).Reference(u => u.Office).LoadAsync();
            return Results.Ok(user.ToDto());
        });

        admin.MapPut("/users/{id:guid}", async (Guid id, SaveUserRequest req, PortalDbContext db, ClaimsPrincipal p) =>
        {
            var user = await db.Users.FindAsync(id);
            if (user is null) return Results.NotFound();
            if (user.Id == p.Id() && (!req.Active || req.Role != nameof(UserRole.Admin)))
                return Results.Problem("Você não pode desativar nem tirar o perfil de administrador de si mesmo.", statusCode: 400);
            var wasActive = user.Active;
            if (await ApplyUserAsync(user, req, db) is { } err) return err;
            if (!string.IsNullOrEmpty(req.Password))
            {
                if (Passwords.Validate(req.Password) is { } perr) return Results.Problem(perr, statusCode: 400);
                user.PasswordHash = Passwords.Hash(user, req.Password);
                user.SecurityStamp = Guid.NewGuid();
            }
            if (wasActive && !user.Active) user.SecurityStamp = Guid.NewGuid(); // derruba sessões abertas
            await db.SaveChangesAsync();
            await db.Entry(user).Reference(u => u.Office).LoadAsync();
            return Results.Ok(user.ToDto());
        });
    }

    private static IResult? ApplyOffice(Office office, SaveOfficeRequest req)
    {
        var name = AccessRequestService.Clean(req.Name, 120);
        if (name is null) return Results.Problem("Informe o nome do consultório.", statusCode: 400);
        office.Name = name;
        office.Floor = AccessRequestService.Clean(req.Floor, 40);
        office.Room = AccessRequestService.Clean(req.Room, 40);
        office.Active = req.Active;
        if (req.Rule is not null)
        {
            if (!Enum.TryParse<AccessRule>(req.Rule, out var rule) || !Enum.IsDefined(rule))
                return Results.Problem("Regra de acesso inválida.", statusCode: 400);
            office.Rule = rule; // vale para os próximos pedidos; os em andamento mantêm a regra do dia
        }
        return null;
    }

    private static async Task<IResult?> ApplyUserAsync(AppUser user, SaveUserRequest req, PortalDbContext db)
    {
        var username = (req.Username ?? "").Trim().ToLowerInvariant();
        if (username.Length < 3 || !username.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            return Results.Problem("Login: pelo menos 3 caracteres, só letras, números, ponto, hífen ou sublinhado.", statusCode: 400);
        if (await db.Users.AnyAsync(u => u.Username == username && u.Id != user.Id))
            return Results.Problem("Já existe um usuário com esse login.", statusCode: 400);
        var display = AccessRequestService.Clean(req.DisplayName, 120);
        if (display is null) return Results.Problem("Informe o nome de exibição.", statusCode: 400);
        if (!Enum.TryParse<UserRole>(req.Role, out var role) || !Enum.IsDefined(role))
            return Results.Problem("Perfil inválido.", statusCode: 400);
        if (role == UserRole.Consultorio)
        {
            if (req.OfficeId is not { } oid || !await db.Offices.AnyAsync(o => o.Id == oid))
                return Results.Problem("Usuário de consultório precisa estar ligado a um consultório.", statusCode: 400);
        }
        var roleChanged = user.Role != role || user.OfficeId != (role == UserRole.Consultorio ? req.OfficeId : null);
        user.Username = username;
        user.DisplayName = display;
        user.Role = role;
        user.OfficeId = role == UserRole.Consultorio ? req.OfficeId : null;
        user.Active = req.Active;
        if (roleChanged) user.SecurityStamp = Guid.NewGuid();
        return null;
    }

    // ------------------------------------------------------------------ chat

    private static void MapChat(RouteGroupBuilder api)
    {
        // Lista de conversas: portaria vê todos os consultórios ativos; consultório vê só a dele.
        api.MapGet("/conversations", async (ClaimsPrincipal p, PortalDbContext db) =>
        {
            var userId = p.Id();
            var offices = db.Offices.Where(o => o.Active);
            if (!p.IsPortaria()) { var mine = p.OfficeId(); offices = offices.Where(o => o.Id == mine); }
            var list = await offices.OrderBy(o => o.Name).ToListAsync();
            var ids = list.Select(o => o.Id).ToList();

            var markers = await db.ReadMarkers.Where(m => m.UserId == userId && ids.Contains(m.OfficeId))
                .ToDictionaryAsync(m => m.OfficeId, m => m.LastReadMessageId);
            var lastIds = await db.Messages.Where(m => ids.Contains(m.OfficeId))
                .GroupBy(m => m.OfficeId).Select(g => g.Max(m => m.Id)).ToListAsync();
            var last = await db.Messages.Include(m => m.Sender).Where(m => lastIds.Contains(m.Id))
                .ToDictionaryAsync(m => m.OfficeId);
            // Não lidas = mensagens de OUTRAS pessoas depois do marcador.
            var unread = new Dictionary<Guid, int>();
            foreach (var id in ids)
            {
                var marker = markers.GetValueOrDefault(id);
                unread[id] = await db.Messages.CountAsync(m => m.OfficeId == id && m.Id > marker
                    && (m.SenderUserId == null || m.SenderUserId != userId));
            }
            var pending = await db.AccessRequests
                .Where(r => ids.Contains(r.OfficeId) && r.Status == RequestStatus.Pending)
                .GroupBy(r => r.OfficeId).Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);

            var result = list.Select(o => new ConversationDto(o.Id, o.Name, o.Floor, o.Room,
                    last.TryGetValue(o.Id, out var lm) ? lm.ToDto() : null,
                    unread[o.Id],
                    pending.GetValueOrDefault(o.Id)))
            // Quem tem pedido pendente e mensagem nova sobe para o topo.
            .OrderByDescending(c => c.PendingRequests > 0)
            .ThenByDescending(c => c.LastMessage?.CreatedAtUtc ?? DateTime.MinValue)
            .ThenBy(c => c.OfficeName);
            return Results.Ok(result);
        });

        api.MapGet("/offices/{officeId:guid}/messages", async (Guid officeId, long? before, ClaimsPrincipal p, PortalDbContext db) =>
        {
            if (!p.CanSeeOffice(officeId)) return Forbidden();
            const int pageSize = 50;
            var q = db.Messages.Include(m => m.Sender).Where(m => m.OfficeId == officeId);
            if (before is { } b) q = q.Where(m => m.Id < b);
            var rows = await q.OrderByDescending(m => m.Id).Take(pageSize + 1).ToListAsync();
            var hasMore = rows.Count > pageSize;
            var messages = rows.Take(pageSize).OrderBy(m => m.Id).Select(m => m.ToDto()).ToList();

            var reqIds = messages.Where(m => m.AccessRequestId != null).Select(m => m.AccessRequestId!.Value).Distinct().ToList();
            var requests = await db.AccessRequests.Include(r => r.Office).Include(r => r.Person).Where(r => reqIds.Contains(r.Id)).ToListAsync();
            return Results.Ok(new MessagesPage(messages, requests.Select(r => r.ToDto()).ToList(), hasMore));
        });

        api.MapPost("/offices/{officeId:guid}/messages", async (
            Guid officeId, SendMessageRequest req, ClaimsPrincipal p, PortalDbContext db, Notifier notifier) =>
        {
            if (!p.CanSeeOffice(officeId)) return Forbidden();
            var body = (req.Body ?? "").Trim();
            if (body.Length == 0) return Results.Problem("Mensagem vazia.", statusCode: 400);
            if (body.Length > 2000) return Results.Problem("Mensagem muito longa (máx. 2000 caracteres).", statusCode: 400);
            var office = await db.Offices.FindAsync(officeId);
            if (office is null || !office.Active) return Results.NotFound();

            var user = await db.Users.FindAsync(p.Id());
            var msg = new Message { OfficeId = officeId, SenderUserId = user!.Id, Sender = user, Kind = MessageKind.Text, Body = body };
            db.Messages.Add(msg);
            await db.SaveChangesAsync();
            await MarkReadAsync(db, user.Id, officeId, msg.Id);

            var dto = msg.ToDto();
            await notifier.MessageAsync(dto);
            notifier.Push(new PushNotice(officeId,
                p.IsPortaria() ? PushAudience.Office : PushAudience.Portaria,
                p.IsPortaria() ? "Portaria" : office.Name,
                body.Length > 120 ? body[..120] + "…" : body,
                $"chat-{officeId}", RequireInteraction: false));
            return Results.Ok(dto);
        });

        api.MapPost("/offices/{officeId:guid}/read", async (Guid officeId, ClaimsPrincipal p, PortalDbContext db) =>
        {
            if (!p.CanSeeOffice(officeId)) return Forbidden();
            var lastId = await db.Messages.Where(m => m.OfficeId == officeId).MaxAsync(m => (long?)m.Id) ?? 0;
            await MarkReadAsync(db, p.Id(), officeId, lastId);
            return Results.NoContent();
        });
    }

    private static async Task MarkReadAsync(PortalDbContext db, Guid userId, Guid officeId, long messageId)
    {
        var marker = await db.ReadMarkers.FindAsync(userId, officeId);
        if (marker is null) db.ReadMarkers.Add(new ReadMarker { UserId = userId, OfficeId = officeId, LastReadMessageId = messageId });
        else if (marker.LastReadMessageId < messageId) marker.LastReadMessageId = messageId;
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ pedidos e pré-cadastros

    private static void MapRequests(RouteGroupBuilder api)
    {
        // Pedido da portaria: multipart (foto da webcam).
        // Pedido da portaria: multipart. A foto é opcional para quem já tem cadastro com foto.
        api.MapPost("/requests", async (
            [FromForm] Guid officeId, [FromForm] string? cpf, [FromForm] string? visitorName, [FromForm] string? phone,
            [FromForm] string? notes, [FromForm] bool? consent, IFormFile? photo,
            ClaimsPrincipal p, AccessRequestService svc, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var (photoInput, error) = await ReadOptionalPhotoAsync(photo, consent == true, o.Value, ct);
            if (error is not null) return Results.Problem(error, statusCode: 400);
            return Results.Ok(await svc.CreateWalkInAsync(p, officeId, new PersonInput(cpf, visitorName, phone), notes, photoInput, ct));
        }).RequireAuthorization(Policies.Portaria).DisableAntiforgery();

        api.MapPost("/requests/{id:guid}/release-exit", async (Guid id, ClaimsPrincipal p, AccessRequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.ReleaseExitAsync(p, id, ct)));

        api.MapPost("/requests/{id:guid}/approve", async (Guid id, DecisionRequest? req, ClaimsPrincipal p, AccessRequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.DecideAsync(p, id, true, req?.Note, ct)));

        api.MapPost("/requests/{id:guid}/deny", async (Guid id, DecisionRequest? req, ClaimsPrincipal p, AccessRequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.DecideAsync(p, id, false, req?.Note, ct)));

        api.MapPost("/requests/{id:guid}/cancel", async (Guid id, ClaimsPrincipal p, AccessRequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.CancelAsync(p, id, ct)));

        api.MapGet("/requests/{id:guid}", async (Guid id, ClaimsPrincipal p, PortalDbContext db) =>
        {
            var r = await db.AccessRequests.Include(x => x.Office).Include(x => x.Person).FirstOrDefaultAsync(x => x.Id == id);
            if (r is null) return Results.NotFound();
            return p.CanSeeOffice(r.OfficeId) ? Results.Ok(r.ToDto()) : Forbidden();
        });

        api.MapGet("/requests/{id:guid}/photo", async (Guid id, ClaimsPrincipal p, PortalDbContext db, HttpContext http) =>
        {
            var r = await db.AccessRequests.AsNoTracking()
                .Where(x => x.Id == id).Select(x => new { x.OfficeId, x.PersonId }).FirstOrDefaultAsync();
            if (r?.PersonId is null) return Results.NotFound();
            if (!p.CanSeeOffice(r.OfficeId)) return Forbidden();
            var photo = await db.PersonPhotos.AsNoTracking().FirstOrDefaultAsync(x => x.PersonId == r.PersonId);
            if (photo is null) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(photo.Bytes, photo.ContentType);
        });

        // Lista do dia / próximos: portaria vê tudo; consultório, só o dele.
        api.MapGet("/requests", async (string? scope, Guid? officeId, ClaimsPrincipal p, PortalDbContext db, TimeProvider clock) =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var q = db.AccessRequests.Include(r => r.Office).Include(r => r.Person).AsQueryable();
            if (!p.IsPortaria()) { var mine = p.OfficeId(); q = q.Where(r => r.OfficeId == mine); }
            else if (officeId is { } oid) q = q.Where(r => r.OfficeId == oid);

            var (dayStart, dayEnd) = LocalDayUtc(now);
            q = scope switch
            {
                "upcoming" => q.Where(r => r.Origin == RequestOrigin.PreRegistration && r.ValidUntilUtc >= now
                                           && (r.Status == RequestStatus.Approved || r.Status == RequestStatus.AwaitingPhoto)),
                "history" => q.Where(r => r.CreatedAtUtc >= now.AddDays(-30)),
                // quem entrou e ainda não saiu (regra 2: o consultório precisa liberar a saída)
                "inside" => q.Where(r => r.EnteredAtUtc != null && r.ExitedAtUtc == null && r.Status == RequestStatus.Approved
                                         && r.ValidUntilUtc >= now.AddHours(-12)),
                // hoje: tudo que vale hoje ou foi criado hoje
                _ => q.Where(r => (r.ValidFromUtc < dayEnd && r.ValidUntilUtc >= dayStart) || r.CreatedAtUtc >= dayStart),
            };
            var list = await q.OrderBy(r => r.ValidFromUtc).Take(500).ToListAsync();
            return Results.Ok(list.Select(r => r.ToDto()));
        });

        api.MapPost("/preregistrations", async (
            [FromForm] string? cpf, [FromForm] string? visitorName, [FromForm] string? phone, [FromForm] string? notes,
            [FromForm] DateTime validFrom, [FromForm] DateTime validUntil, [FromForm] bool? consent, IFormFile? photo,
            ClaimsPrincipal p, AccessRequestService svc, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var (photoInput, error) = await ReadOptionalPhotoAsync(photo, consent == true, o.Value, ct);
            if (error is not null) return Results.Problem(error, statusCode: 400);
            return Results.Ok(await svc.CreatePreRegistrationAsync(p,
                new PersonInput(cpf, visitorName, phone), notes,
                AsUtc(validFrom), AsUtc(validUntil), photoInput, ct));
        }).RequireAuthorization(Policies.Consultorio).DisableAntiforgery();
    }

    // ------------------------------------------------------------------ selfie (público, sem login)

    private static void MapSelfie(RouteGroupBuilder selfie)
    {
        selfie.MapGet("/{token}", async (string token, AccessRequestService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetSelfieInfoAsync(token, ct)));

        selfie.MapPost("/{token}", async (
            string token, IFormFile? photo, [FromForm] bool? consent,
            AccessRequestService svc, IOptions<PortalOptions> o, CancellationToken ct) =>
        {
            var (bytes, type, error) = await PhotoRules.ReadAsync(photo, o.Value.MaxPhotoBytes, ct);
            if (error is not null) return Results.Problem(error, statusCode: 400);
            await svc.SubmitSelfieAsync(token, bytes!, type!, consent == true, ct);
            return Results.NoContent();
        }).DisableAntiforgery();
    }

    // ------------------------------------------------------------------ push

    private static void MapPush(RouteGroupBuilder push)
    {
        push.MapGet("/vapid-public-key", async (VapidKeys keys, CancellationToken ct) =>
            Results.Ok(new { publicKey = (await keys.GetAsync(ct)).PublicKey }));

        push.MapPost("/subscribe", async (PushSubscribeRequest req, ClaimsPrincipal p, PortalDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(req.Endpoint) || !Uri.TryCreate(req.Endpoint, UriKind.Absolute, out var uri)
                || uri.Scheme != "https" || req.Keys?.P256dh is null || req.Keys.Auth is null)
                return Results.Problem("Inscrição de notificação inválida.", statusCode: 400);
            var existing = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.Endpoint == req.Endpoint);
            if (existing is null)
                db.PushSubscriptions.Add(new PushSubscription { UserId = p.Id(), Endpoint = req.Endpoint, P256dh = req.Keys.P256dh, Auth = req.Keys.Auth });
            else
            {
                // Mesmo navegador, outro usuário logou: a inscrição passa a ser do novo usuário.
                existing.UserId = p.Id(); existing.P256dh = req.Keys.P256dh; existing.Auth = req.Keys.Auth;
            }
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireAuthorization();

        // "Testar notificação": manda um push só para os aparelhos do próprio usuário e diz quantos.
        push.MapPost("/test", async (ClaimsPrincipal p, PortalDbContext db, PushSender sender, CancellationToken ct) =>
        {
            var result = await sender.SendTestAsync(p.Id(), ct);
            return Results.Ok(result);
        }).RequireAuthorization();

        push.MapPost("/unsubscribe", async (PushSubscribeRequest req, ClaimsPrincipal p, PortalDbContext db) =>
        {
            await db.PushSubscriptions.Where(s => s.Endpoint == req.Endpoint && s.UserId == p.Id()).ExecuteDeleteAsync();
            return Results.NoContent();
        }).RequireAuthorization();
    }

    // ------------------------------------------------------------------ Ponte (HTTP)

    private static void MapBridge(RouteGroupBuilder bridge)
    {
        bridge.MapGet("/status", async (BridgeConnectionTracker tracker, PortalDbContext db) =>
            Results.Ok(new BridgeStatusDto(tracker.Connected, Mapping.Utc(tracker.LastSeenUtc),
                await db.Outbox.CountAsync(c => c.AckedAtUtc == null))))
            .RequireAuthorization(Policies.Portaria);

        bridge.MapGet("/requests/{id:guid}/photo", async (Guid id, HttpContext http, PortalDbContext db, IOptions<BridgeOptions> o) =>
        {
            if (!BridgeKey.IsValid(http.Request.Headers[BridgeHubRoutes.KeyHeader], o.Value.ApiKey))
                return Results.Unauthorized();
            var personId = await db.AccessRequests.AsNoTracking().Where(x => x.Id == id)
                .Select(x => x.PersonId).FirstOrDefaultAsync();
            var photo = personId is null ? null
                : await db.PersonPhotos.AsNoTracking().FirstOrDefaultAsync(x => x.PersonId == personId);
            if (photo is null) return Results.NotFound();
            return Results.File(photo.Bytes, photo.ContentType);
        });
    }

    // ------------------------------------------------------------------ auxiliares

    private static async Task<(PhotoInput Photo, string? Error)> ReadOptionalPhotoAsync(
        IFormFile? file, bool consent, PortalOptions o, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return (PhotoInput.None, null);
        var (bytes, type, error) = await PhotoRules.ReadAsync(file, o.MaxPhotoBytes, ct);
        return error is not null ? (PhotoInput.None, error) : (new PhotoInput(bytes, type, consent), null);
    }

    private static IResult Forbidden() => Results.Problem("Você não tem acesso a este consultório.", statusCode: 403);

    /// <summary>Datas do formulário chegam com offset (ISO do navegador); sem offset, tratamos como UTC.</summary>
    private static DateTime AsUtc(DateTime d) => d.Kind switch
    {
        DateTimeKind.Local => d.ToUniversalTime(),
        DateTimeKind.Utc => d,
        _ => DateTime.SpecifyKind(d, DateTimeKind.Utc),
    };

    private static (DateTime Start, DateTime End) LocalDayUtc(DateTime nowUtc)
    {
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"); }
        catch { tz = TimeZoneInfo.Utc; }
        var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz).Date;
        var start = TimeZoneInfo.ConvertTimeToUtc(local, tz);
        return (start, start.AddDays(1));
    }
}
