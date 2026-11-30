using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Portaria.Portal.Auth;
using Portaria.Portal.Contracts;
using Portaria.Portal.Data;
using Portaria.Portal.Domain;
using Portaria.Portal.Realtime;
using Portaria.Shared;

namespace Portaria.Portal.Services;

/// <summary>Erro de regra de negócio, com mensagem pronta para a tela. Vira HTTP 400/403/404/409.</summary>
public sealed class BusinessException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
    public static BusinessException BadRequest(string m) => new(400, m);
    public static BusinessException Forbidden(string m = "Você não tem acesso a este consultório.") => new(403, m);
    public static BusinessException NotFound(string m = "Não encontrado.") => new(404, m);
    public static BusinessException Conflict(string m) => new(409, m);
}

public sealed record VisitorInput(string? Name, string? Document, string? Phone, string? Notes);

/// <summary>
/// Regras dos pedidos de acesso — o coração do sistema. Toda mudança de estado passa por aqui
/// para que chat, tempo real, push e comandos à Ponte fiquem sempre coerentes.
/// </summary>
public sealed class AccessRequestService(
    PortalDbContext db,
    Notifier notifier,
    BridgeDispatcher dispatcher,
    IOptions<PortalOptions> options,
    TimeProvider clock,
    ILogger<AccessRequestService> logger)
{
    private readonly PortalOptions _o = options.Value;
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly TimeZoneInfo Brasilia = FindBrasilia();

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    // ------------------------------------------------------------------ portaria → consultório

    public async Task<AccessRequestDto> CreateWalkInAsync(
        ClaimsPrincipal user, Guid officeId, VisitorInput input, byte[] photo, string contentType, CancellationToken ct)
    {
        if (!user.IsPortaria()) throw BusinessException.Forbidden("Só a portaria pode pedir liberação.");
        var office = await ActiveOfficeAsync(officeId, ct);
        var name = RequireName(input.Name);

        var request = new AccessRequest
        {
            OfficeId = office.Id,
            Office = office,
            Origin = RequestOrigin.Portaria,
            Status = RequestStatus.Pending,
            VisitorName = name,
            Document = Clean(input.Document, 40),
            Phone = Clean(input.Phone, 40),
            Notes = Clean(input.Notes, 500),
            Photo = photo,
            PhotoContentType = contentType,
            // A portaria declara que informou o visitante sobre o uso da foto (aviso na tela).
            ConsentAtUtc = Now,
            ValidFromUtc = Now,
            ValidUntilUtc = Now.AddHours(_o.WalkInValidityHours),
            CreatedByUserId = user.Id(),
            CreatedByName = user.Name(),
        };
        db.AccessRequests.Add(request);
        var msg = AddMessage(office.Id, user.Id(), MessageKind.AccessRequest,
            $"{name} está na portaria e pediu para subir.", request.Id);
        await db.SaveChangesAsync(ct);

        await PublishAsync(request, msg);
        notifier.Push(new PushNotice(office.Id, PushAudience.Office,
            "Visitante na portaria", $"{name} aguarda liberação. Toque para liberar ou recusar.",
            $"req-{request.Id}", RequireInteraction: true));
        return request.ToDto();
    }

    public async Task<AccessRequestDto> DecideAsync(ClaimsPrincipal user, Guid requestId, bool approve, string? note, CancellationToken ct)
    {
        var request = await LoadAsync(requestId, ct);
        // Quem decide é o consultório. Admin também pode (suporte), portaria não.
        if (!(user.OfficeId() == request.OfficeId || user.Role() == UserRole.Admin))
            throw BusinessException.Forbidden("Só o consultório pode liberar ou recusar.");
        if (request.Status != RequestStatus.Pending)
            throw BusinessException.Conflict(AlreadyHandled(request));

        request.Status = approve ? RequestStatus.Approved : RequestStatus.Denied;
        request.DecidedByUserId = user.Id();
        request.DecidedByName = user.Name();
        request.DecidedAtUtc = Now;
        request.DecisionNote = Clean(note, 500);
        if (approve)
        {
            // A validade conta a partir da liberação, não da chegada.
            request.ValidFromUtc = Now;
            request.ValidUntilUtc = Now.AddHours(_o.WalkInValidityHours);
            Enqueue(request, BridgeCommandType.RegisterVisitor);
        }
        else
        {
            PurgePhoto(request);
        }
        Touch(request);

        var text = approve
            ? $"{user.Name()} liberou a entrada de {request.VisitorName}."
            : $"{user.Name()} recusou a entrada de {request.VisitorName}.";
        if (request.DecisionNote is { } n) text += $" Observação: {n}";
        var msg = AddMessage(request.OfficeId, user.Id(), MessageKind.System, text, request.Id);

        await SaveAsync(ct);
        await PublishAsync(request, msg);
        notifier.Push(new PushNotice(request.OfficeId, PushAudience.Portaria,
            approve ? $"Liberado: {request.VisitorName}" : $"Recusado: {request.VisitorName}",
            $"{request.Office!.Name}" + (request.DecisionNote is { } dn ? $" — {dn}" : ""),
            $"req-{request.Id}", RequireInteraction: false));
        if (approve) dispatcher.Kick();
        return request.ToDto();
    }

    // ------------------------------------------------------------------ pré-cadastro

    public async Task<AccessRequestDto> CreatePreRegistrationAsync(
        ClaimsPrincipal user, VisitorInput input, DateTime validFromUtc, DateTime validUntilUtc,
        byte[]? photo, string? contentType, CancellationToken ct)
    {
        var officeId = user.OfficeId() ?? throw BusinessException.Forbidden("Pré-cadastro é feito pelo consultório.");
        var office = await ActiveOfficeAsync(officeId, ct);
        var name = RequireName(input.Name);
        validFromUtc = DateTime.SpecifyKind(validFromUtc, DateTimeKind.Utc);
        validUntilUtc = DateTime.SpecifyKind(validUntilUtc, DateTimeKind.Utc);

        if (validUntilUtc <= validFromUtc) throw BusinessException.BadRequest("O horário final precisa ser depois do inicial.");
        if (validUntilUtc <= Now) throw BusinessException.BadRequest("Esse horário já passou.");
        if (validFromUtc > Now.AddDays(_o.PreRegistrationMaxDaysAhead))
            throw BusinessException.BadRequest($"Pré-cadastro só até {_o.PreRegistrationMaxDaysAhead} dias à frente.");
        if (validUntilUtc - validFromUtc > TimeSpan.FromDays(_o.PreRegistrationMaxSpanDays))
            throw BusinessException.BadRequest($"A validade máxima é de {_o.PreRegistrationMaxSpanDays} dias.");

        var request = new AccessRequest
        {
            OfficeId = office.Id,
            Office = office,
            Origin = RequestOrigin.PreRegistration,
            VisitorName = name,
            Document = Clean(input.Document, 40),
            Phone = Clean(input.Phone, 40),
            Notes = Clean(input.Notes, 500),
            ValidFromUtc = validFromUtc,
            ValidUntilUtc = validUntilUtc,
            CreatedByUserId = user.Id(),
            CreatedByName = user.Name(),
            DecidedByUserId = user.Id(),
            DecidedByName = user.Name(),
            DecidedAtUtc = Now,
        };

        string text;
        if (photo is not null)
        {
            request.Status = RequestStatus.Approved;
            request.Photo = photo;
            request.PhotoContentType = contentType;
            request.ConsentAtUtc = Now;
            Enqueue(request, BridgeCommandType.RegisterVisitor);
            text = $"Pré-cadastro: {name} — {Window(request)}. Entra direto pela catraca.";
        }
        else
        {
            request.Status = RequestStatus.AwaitingPhoto;
            request.SelfieToken = NewToken();
            text = $"Pré-cadastro: {name} — {Window(request)}. Aguardando a foto do visitante pelo link.";
        }
        db.AccessRequests.Add(request);
        var msg = AddMessage(office.Id, user.Id(), MessageKind.System, text, request.Id);
        await db.SaveChangesAsync(ct);

        await PublishAsync(request, msg);
        if (request.Status == RequestStatus.Approved) dispatcher.Kick();
        return request.ToDto();
    }

    public async Task<SelfieInfoDto> GetSelfieInfoAsync(string token, CancellationToken ct)
    {
        var request = await SelfieRequestAsync(token, ct);
        return new SelfieInfoDto(_o.BuildingName, request.Office!.Name, request.VisitorName,
            Mapping.Utc(request.ValidFromUtc), Mapping.Utc(request.ValidUntilUtc));
    }

    public async Task SubmitSelfieAsync(string token, byte[] photo, string contentType, bool consent, CancellationToken ct)
    {
        if (!consent) throw BusinessException.BadRequest("Para entrar pelo reconhecimento facial, é preciso concordar com o uso da foto.");
        var request = await SelfieRequestAsync(token, ct);

        request.Photo = photo;
        request.PhotoContentType = contentType;
        request.ConsentAtUtc = Now;
        request.SelfieToken = null; // link de uso único
        request.Status = RequestStatus.Approved;
        Enqueue(request, BridgeCommandType.RegisterVisitor);
        Touch(request);
        var msg = AddMessage(request.OfficeId, null, MessageKind.System,
            $"{request.VisitorName} enviou a foto. Entra direto pela catraca — {Window(request)}.", request.Id);
        await SaveAsync(ct);

        await PublishAsync(request, msg);
        dispatcher.Kick();
    }

    // ------------------------------------------------------------------ cancelar

    public async Task<AccessRequestDto> CancelAsync(ClaimsPrincipal user, Guid requestId, CancellationToken ct)
    {
        var request = await LoadAsync(requestId, ct);
        if (!user.CanSeeOffice(request.OfficeId)) throw BusinessException.Forbidden();
        if (request.Status is not (RequestStatus.Pending or RequestStatus.Approved or RequestStatus.AwaitingPhoto))
            throw BusinessException.Conflict(AlreadyHandled(request));

        request.Status = RequestStatus.Cancelled;
        request.SelfieToken = null;
        PurgePhoto(request);

        // Se o cadastro ainda não saiu do Portal, basta não enviar; se já saiu, manda remover.
        var unsentRegister = await db.Outbox.FirstOrDefaultAsync(
            c => c.AccessRequestId == request.Id && c.Type == BridgeCommandType.RegisterVisitor && c.AckedAtUtc == null, ct);
        if (unsentRegister is not null)
        {
            db.Outbox.Remove(unsentRegister);
            request.AccessStatus = AccessStatus.NotSent;
        }
        else if (request.AccessStatus is not (AccessStatus.NotSent or AccessStatus.Revoked))
        {
            Enqueue(request, BridgeCommandType.RevokeVisitor);
        }
        Touch(request);

        var msg = AddMessage(request.OfficeId, user.Id(), MessageKind.System,
            $"{user.Name()} cancelou o acesso de {request.VisitorName}.", request.Id);
        await SaveAsync(ct);
        await PublishAsync(request, msg);
        dispatcher.Kick();
        return request.ToDto();
    }

    // ------------------------------------------------------------------ Ponte

    public async Task AckCommandAsync(Guid commandId)
    {
        var cmd = await db.Outbox.FindAsync(commandId);
        if (cmd is null || cmd.AckedAtUtc is not null) return;
        cmd.AckedAtUtc = Now;
        await db.SaveChangesAsync();
    }

    public async Task ApplyReportAsync(BridgeReport report)
    {
        if (await db.ProcessedReports.AnyAsync(p => p.Id == report.ReportId)) return; // repetido
        db.ProcessedReports.Add(new ProcessedReport { Id = report.ReportId, ProcessedAtUtc = Now });

        var request = await db.AccessRequests.Include(r => r.Office).FirstOrDefaultAsync(r => r.Id == report.AccessRequestId);
        if (request is null)
        {
            await db.SaveChangesAsync();
            return;
        }

        Message? msg = null;
        PushNotice? push = null;
        var name = request.VisitorName;
        var officeName = request.Office!.Name;

        switch (report.Kind)
        {
            case BridgeReportKind.Scheduled:
                if (request.AccessStatus < AccessStatus.Scheduled) request.AccessStatus = AccessStatus.Scheduled;
                break;

            case BridgeReportKind.Registering:
                if (request.AccessStatus < AccessStatus.Registering) request.AccessStatus = AccessStatus.Registering;
                request.AccessMessage = null;
                break;

            case BridgeReportKind.Registered:
                request.AccessStatus = AccessStatus.Registered;
                request.AccessMessage = null;
                PurgePhoto(request); // missão cumprida: a foto agora só existe no servidor do prédio
                if (request.Origin == RequestOrigin.Portaria && request.Status == RequestStatus.Approved)
                {
                    msg = AddMessage(request.OfficeId, null, MessageKind.System,
                        $"Face de {name} cadastrada na catraca. Pode subir.", request.Id);
                    push = new PushNotice(request.OfficeId, PushAudience.Portaria,
                        $"{name} pode subir", $"Catraca liberada — {officeName}.", $"req-{request.Id}", false);
                }
                else if (request.Origin == RequestOrigin.PreRegistration && request.Status == RequestStatus.Approved)
                {
                    msg = AddMessage(request.OfficeId, null, MessageKind.System,
                        $"Pré-cadastro de {name} pronto na catraca ({Window(request)}).", request.Id);
                }
                break;

            case BridgeReportKind.Failed:
                request.AccessStatus = AccessStatus.Failed;
                request.AccessMessage = Clean(report.Message, 500) ?? "Falha ao cadastrar na catraca.";
                msg = AddMessage(request.OfficeId, null, MessageKind.System,
                    $"Não foi possível cadastrar {name} na catraca: {request.AccessMessage}", request.Id);
                push = new PushNotice(request.OfficeId, PushAudience.Both,
                    $"Falha no cadastro de {name}", request.AccessMessage, $"req-{request.Id}", true);
                break;

            case BridgeReportKind.Revoked:
                request.AccessStatus = AccessStatus.Revoked;
                break;

            case BridgeReportKind.Entered:
                if (request.EnteredAtUtc is null)
                {
                    request.EnteredAtUtc = DateTime.SpecifyKind(report.OccurredAtUtc, DateTimeKind.Utc);
                    var where = string.IsNullOrWhiteSpace(report.Where) ? "" : $" ({report.Where})";
                    msg = AddMessage(request.OfficeId, null, MessageKind.System,
                        $"{name} entrou às {Local(request.EnteredAtUtc.Value):HH:mm}{where}.", request.Id);
                    push = new PushNotice(request.OfficeId, PushAudience.Office,
                        $"{name} entrou", $"Passou pela catraca às {Local(request.EnteredAtUtc.Value):HH:mm}.",
                        $"req-{request.Id}", false);
                }
                break;
        }
        Touch(request);

        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException)
        {
            // Alguém mexeu no pedido ao mesmo tempo; a Ponte reenvia o relatório (que não foi marcado como processado).
            logger.LogInformation("Relatório {ReportId} conflitou com outra alteração; será reprocessado.", report.ReportId);
            throw;
        }
        await PublishAsync(request, msg);
        if (push is not null) notifier.Push(push);
    }

    /// <summary>Monta o comando para a Ponte (chamado pelo dispatcher na hora de enviar).</summary>
    public static BridgeCommand BuildCommand(OutboxCommand cmd, AccessRequest r) => new(
        cmd.Id, cmd.Type, r.Id, r.VisitorName, r.Document,
        Mapping.Utc(r.ValidFromUtc), Mapping.Utc(r.ValidUntilUtc),
        HasPhoto: r.Photo is not null,
        Notes: $"Portaria · {r.Office?.Name}" + (r.Origin == RequestOrigin.PreRegistration ? " · pré-cadastro" : ""));

    // ------------------------------------------------------------------ rotinas (expiração, LGPD)

    /// <summary>Expira pedidos sem resposta e apaga fotos que não precisam mais existir.</summary>
    public async Task<int> RunHousekeepingAsync(CancellationToken ct)
    {
        var changed = 0;
        var pendingLimit = Now.AddMinutes(-_o.PendingTimeoutMinutes);
        var stale = await db.AccessRequests.Include(r => r.Office)
            .Where(r => (r.Status == RequestStatus.Pending && r.CreatedAtUtc < pendingLimit)
                        || (r.Status == RequestStatus.AwaitingPhoto && r.ValidUntilUtc < Now))
            .ToListAsync(ct);
        foreach (var r in stale)
        {
            var text = r.Status == RequestStatus.Pending
                ? $"Pedido de {r.VisitorName} expirou sem resposta do consultório."
                : $"Pré-cadastro de {r.VisitorName} venceu sem a foto.";
            r.Status = RequestStatus.Expired;
            r.SelfieToken = null;
            PurgePhoto(r);
            Touch(r);
            var msg = AddMessage(r.OfficeId, null, MessageKind.System, text, r.Id);
            await db.SaveChangesAsync(ct);
            await PublishAsync(r, msg);
            changed++;
        }

        // Teto de retenção: nenhuma foto passa de N horas após o fim da validade, aconteça o que for.
        var retentionLimit = Now.AddHours(-_o.PhotoMaxRetentionHours);
        var old = await db.AccessRequests
            .Where(r => r.Photo != null && r.ValidUntilUtc < retentionLimit)
            .ToListAsync(ct);
        foreach (var r in old) { PurgePhoto(r); Touch(r); changed++; }

        // Relatórios processados só servem para deduplicar reenvios recentes.
        var reportLimit = Now.AddDays(-7);
        await db.ProcessedReports.Where(p => p.ProcessedAtUtc < reportLimit).ExecuteDeleteAsync(ct);

        await db.SaveChangesAsync(ct);
        return changed;
    }

    // ------------------------------------------------------------------ auxiliares

    private void Enqueue(AccessRequest request, BridgeCommandType type)
    {
        db.Outbox.Add(new OutboxCommand { AccessRequestId = request.Id, Type = type, CreatedAtUtc = Now });
        if (type == BridgeCommandType.RegisterVisitor)
        {
            request.AccessStatus = AccessStatus.Queued;
            request.AccessMessage = null;
        }
    }

    private Message AddMessage(Guid officeId, Guid? senderId, MessageKind kind, string body, Guid? requestId)
    {
        var m = new Message
        {
            OfficeId = officeId, SenderUserId = senderId, Kind = kind, Body = body,
            AccessRequestId = requestId, CreatedAtUtc = Now,
        };
        db.Messages.Add(m);
        return m;
    }

    private async Task PublishAsync(AccessRequest request, Message? message)
    {
        await notifier.RequestAsync(request.ToDto());
        if (message is not null)
        {
            if (message.SenderUserId is { } sid && message.Sender is null)
                message.Sender = await db.Users.FindAsync(sid);
            await notifier.MessageAsync(message.ToDto());
        }
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            throw BusinessException.Conflict("Este pedido acabou de ser alterado por outra pessoa. Atualize a tela.");
        }
    }

    private static void PurgePhoto(AccessRequest r)
    {
        if (r.Photo is null) return;
        r.Photo = null;
        r.PhotoContentType = null;
        r.PhotoPurgedAtUtc = DateTime.UtcNow;
    }

    private void Touch(AccessRequest r)
    {
        r.UpdatedAtUtc = Now;
        r.Version = Guid.NewGuid();
    }

    private async Task<AccessRequest> LoadAsync(Guid id, CancellationToken ct) =>
        await db.AccessRequests.Include(r => r.Office).FirstOrDefaultAsync(r => r.Id == id, ct)
        ?? throw BusinessException.NotFound("Pedido não encontrado.");

    private async Task<Office> ActiveOfficeAsync(Guid officeId, CancellationToken ct)
    {
        var office = await db.Offices.FirstOrDefaultAsync(o => o.Id == officeId, ct)
                     ?? throw BusinessException.NotFound("Consultório não encontrado.");
        if (!office.Active) throw BusinessException.BadRequest("Este consultório está desativado.");
        return office;
    }

    private async Task<AccessRequest> SelfieRequestAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 64) throw BusinessException.NotFound("Link inválido ou já usado.");
        var request = await db.AccessRequests.Include(r => r.Office)
            .FirstOrDefaultAsync(r => r.SelfieToken == token && r.Status == RequestStatus.AwaitingPhoto, ct);
        if (request is null || request.ValidUntilUtc < Now) throw BusinessException.NotFound("Link inválido, vencido ou já usado.");
        return request;
    }

    private static string RequireName(string? name)
    {
        var n = Clean(name, 120);
        if (n is null || n.Length < 3) throw BusinessException.BadRequest("Informe o nome completo do visitante.");
        return n;
    }

    internal static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return v.Length > max ? v[..max] : v;
    }

    private static string AlreadyHandled(AccessRequest r) => r.Status switch
    {
        RequestStatus.Approved => $"Este pedido já foi liberado por {r.DecidedByName}.",
        RequestStatus.Denied => $"Este pedido já foi recusado por {r.DecidedByName}.",
        RequestStatus.Cancelled => "Este pedido foi cancelado.",
        RequestStatus.Expired => "Este pedido expirou.",
        _ => "Este pedido não pode mais ser alterado.",
    };

    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Brasilia);

    private static string Window(AccessRequest r)
    {
        var from = Local(r.ValidFromUtc);
        var until = Local(r.ValidUntilUtc);
        return from.Date == until.Date
            ? $"{from.ToString("ddd dd/MM", PtBr)}, {from:HH:mm}–{until:HH:mm}"
            : $"{from.ToString("dd/MM HH:mm", PtBr)} até {until.ToString("dd/MM HH:mm", PtBr)}";
    }

    private static TimeZoneInfo FindBrasilia()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"); }
        catch { return TimeZoneInfo.CreateCustomTimeZone("BRT", TimeSpan.FromHours(-3), "BRT", "BRT"); }
    }
}
