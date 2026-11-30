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

/// <summary>Quem está entrando: o CPF é obrigatório; nome só é usado quando o CPF ainda não tem cadastro.</summary>
public sealed record PersonInput(string? Cpf, string? Name, string? Phone);

/// <summary>Foto enviada agora (opcional para quem já tem cadastro com foto) e a declaração de aviso/consentimento.</summary>
public sealed record PhotoInput(byte[]? Bytes, string? ContentType, bool Consent)
{
    public static readonly PhotoInput None = new(null, null, false);
}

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

    // ------------------------------------------------------------------ cadastro de pessoas

    /// <summary>
    /// Encontra a pessoa pelo CPF ou cria o cadastro. Quem já existe mantém o nome cadastrado
    /// (só a administração edita); uma foto nova substitui a anterior (rosto atualizado).
    /// </summary>
    private async Task<Person> ResolvePersonAsync(ClaimsPrincipal user, PersonInput input, PhotoInput photo, CancellationToken ct)
    {
        var cpf = Cpf.Normalize(input.Cpf) ?? throw BusinessException.BadRequest("CPF inválido. Confira os 11 números.");
        if (photo.Bytes is not null && !photo.Consent)
            throw BusinessException.BadRequest("Confirme que a pessoa foi informada sobre o uso da foto.");

        var person = await db.People.FirstOrDefaultAsync(p => p.Cpf == cpf, ct);
        if (person is null)
        {
            person = new Person
            {
                Cpf = cpf,
                Name = RequireName(input.Name),
                Phone = Clean(input.Phone, 40),
                CreatedAtUtc = Now,
                CreatedByName = user.Name(),
            };
            db.People.Add(person);
        }
        else if (person.Phone is null && Clean(input.Phone, 40) is { } phone)
        {
            person.Phone = phone;
        }

        if (photo.Bytes is not null)
            await SetPhotoAsync(person, photo.Bytes, photo.ContentType ?? "image/jpeg", ct);
        return person;
    }

    private async Task SetPhotoAsync(Person person, byte[] bytes, string contentType, CancellationToken ct)
    {
        var stored = await db.PersonPhotos.FindAsync([person.Id], ct);
        if (stored is null) db.PersonPhotos.Add(new PersonPhoto { PersonId = person.Id, Bytes = bytes, ContentType = contentType });
        else { stored.Bytes = bytes; stored.ContentType = contentType; }
        person.PhotoUpdatedAtUtc = Now;
        person.ConsentAtUtc = Now;
    }

    /// <summary>Grava, tratando a corrida de dois cadastros do mesmo CPF ao mesmo tempo.</summary>
    private async Task SaveNewAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            throw BusinessException.Conflict("Esse CPF acabou de ser cadastrado por outra pessoa. Busque o CPF de novo.");
        }
    }

    // ------------------------------------------------------------------ portaria → consultório

    public async Task<AccessRequestDto> CreateWalkInAsync(
        ClaimsPrincipal user, Guid officeId, PersonInput input, string? notes, PhotoInput photo, CancellationToken ct)
    {
        if (!user.IsPortaria()) throw BusinessException.Forbidden("Só a portaria pode pedir liberação.");
        var office = await ActiveOfficeAsync(officeId, ct);
        var person = await ResolvePersonAsync(user, input, photo, ct);
        if (person.PhotoUpdatedAtUtc is null) throw BusinessException.BadRequest("Tire a foto da pessoa — é ela que abre a catraca.");

        var request = NewRequest(office, person, RequestOrigin.Portaria, user, notes);
        request.Status = RequestStatus.Pending;
        request.ValidFromUtc = Now;
        request.ValidUntilUtc = Now.AddHours(_o.WalkInValidityHours);
        db.AccessRequests.Add(request);
        var msg = AddMessage(office.Id, user.Id(), MessageKind.AccessRequest,
            $"{person.Name} está na portaria e pediu para subir.", request.Id);
        await SaveNewAsync(ct);

        await PublishAsync(request, msg);
        notifier.Push(new PushNotice(office.Id, PushAudience.Office,
            "Visitante na portaria", $"{person.Name} aguarda liberação. Toque para liberar ou recusar.",
            $"req-{request.Id}", RequireInteraction: true, Urgent: true));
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
            $"req-{request.Id}", RequireInteraction: false, Urgent: true));
        if (approve) dispatcher.Kick();
        return request.ToDto();
    }

    // ------------------------------------------------------------------ pré-cadastro

    public async Task<AccessRequestDto> CreatePreRegistrationAsync(
        ClaimsPrincipal user, PersonInput input, string? notes, DateTime validFromUtc, DateTime validUntilUtc,
        PhotoInput photo, CancellationToken ct)
    {
        var officeId = user.OfficeId() ?? throw BusinessException.Forbidden("Pré-cadastro é feito pelo consultório.");
        var office = await ActiveOfficeAsync(officeId, ct);
        validFromUtc = DateTime.SpecifyKind(validFromUtc, DateTimeKind.Utc);
        validUntilUtc = DateTime.SpecifyKind(validUntilUtc, DateTimeKind.Utc);

        if (validUntilUtc <= validFromUtc) throw BusinessException.BadRequest("O horário final precisa ser depois do inicial.");
        if (validUntilUtc <= Now) throw BusinessException.BadRequest("Esse horário já passou.");
        if (validFromUtc > Now.AddDays(_o.PreRegistrationMaxDaysAhead))
            throw BusinessException.BadRequest($"Pré-cadastro só até {_o.PreRegistrationMaxDaysAhead} dias à frente.");
        if (validUntilUtc - validFromUtc > TimeSpan.FromDays(_o.PreRegistrationMaxSpanDays))
            throw BusinessException.BadRequest($"A validade máxima é de {_o.PreRegistrationMaxSpanDays} dias.");

        var person = await ResolvePersonAsync(user, input, photo, ct);
        var request = NewRequest(office, person, RequestOrigin.PreRegistration, user, notes);
        request.ValidFromUtc = validFromUtc;
        request.ValidUntilUtc = validUntilUtc;
        request.DecidedByUserId = user.Id();
        request.DecidedByName = user.Name();
        request.DecidedAtUtc = Now;

        string text;
        if (person.PhotoUpdatedAtUtc is not null)
        {
            // Foto nova agora, ou a do cadastro de uma visita anterior: entra direto.
            request.Status = RequestStatus.Approved;
            Enqueue(request, BridgeCommandType.RegisterVisitor);
            text = $"Pré-cadastro: {person.Name} — {Window(request)}. Entra direto pela catraca.";
        }
        else
        {
            request.Status = RequestStatus.AwaitingPhoto;
            request.SelfieToken = NewToken();
            text = $"Pré-cadastro: {person.Name} — {Window(request)}. Aguardando a foto do visitante pelo link.";
        }
        db.AccessRequests.Add(request);
        var msg = AddMessage(office.Id, user.Id(), MessageKind.System, text, request.Id);
        await SaveNewAsync(ct);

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
        var person = request.Person ?? throw BusinessException.NotFound("Link inválido, vencido ou já usado.");

        await SetPhotoAsync(person, photo, contentType, ct);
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

    // ------------------------------------------------------------------ saída (regra 2)

    /// <summary>Regra 2: o consultório libera a saída — a face vai para as leitoras de saída.</summary>
    public async Task<AccessRequestDto> ReleaseExitAsync(ClaimsPrincipal user, Guid requestId, CancellationToken ct)
    {
        var request = await LoadAsync(requestId, ct);
        if (!(user.OfficeId() == request.OfficeId || user.Role() == UserRole.Admin))
            throw BusinessException.Forbidden("Só o consultório pode liberar a saída.");
        if (request.Rule != AccessRule.ExitRelease)
            throw BusinessException.BadRequest("Neste consultório a saída já é liberada junto com a entrada.");
        if (request.Status != RequestStatus.Approved)
            throw BusinessException.Conflict(AlreadyHandled(request));
        if (request.ExitedAtUtc is not null) throw BusinessException.Conflict($"{request.VisitorName} já saiu.");
        if (request.ExitReleasedAtUtc is not null)
            throw BusinessException.Conflict($"A saída já foi liberada por {request.ExitReleasedByName}.");

        request.ExitReleasedAtUtc = Now;
        request.ExitReleasedByName = user.Name();
        Enqueue(request, BridgeCommandType.AllowExit);
        Touch(request);
        var msg = AddMessage(request.OfficeId, user.Id(), MessageKind.System,
            $"{user.Name()} liberou a saída de {request.VisitorName}.", request.Id);
        await SaveAsync(ct);

        await PublishAsync(request, msg);
        notifier.Push(new PushNotice(request.OfficeId, PushAudience.Portaria,
            $"Saída liberada: {request.VisitorName}", request.Office!.Name, $"req-{request.Id}", false, false));
        dispatcher.Kick();
        return request.ToDto();
    }

    // ------------------------------------------------------------------ cancelar

    public async Task<AccessRequestDto> CancelAsync(ClaimsPrincipal user, Guid requestId, CancellationToken ct)
    {
        var request = await LoadAsync(requestId, ct);
        if (!user.CanSeeOffice(request.OfficeId)) throw BusinessException.Forbidden();
        if (request.Status is not (RequestStatus.Pending or RequestStatus.Approved or RequestStatus.AwaitingPhoto))
            throw BusinessException.Conflict(AlreadyHandled(request));
        // Já dentro do prédio: cancelar tiraria a face da saída e prenderia a pessoa na catraca.
        if (request.EnteredAtUtc is not null && request.ExitedAtUtc is null)
            throw BusinessException.Conflict(request.Rule == AccessRule.ExitRelease
                ? $"{request.VisitorName} já entrou. Use \"Liberar saída\" quando ele puder sair."
                : $"{request.VisitorName} já entrou; a face sai da leitora sozinha quando ele passar na saída.");

        request.Status = RequestStatus.Cancelled;
        request.SelfieToken = null;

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

        var request = await db.AccessRequests.Include(r => r.Office).Include(r => r.Person)
            .FirstOrDefaultAsync(r => r.Id == report.AccessRequestId);
        if (request is null)
        {
            await db.SaveChangesAsync();
            return;
        }

        Message? msg = null;
        PushNotice? push = null;
        var name = request.VisitorName;
        var officeName = request.Office!.Name;
        var at = DateTime.SpecifyKind(report.OccurredAtUtc, DateTimeKind.Utc);

        switch (report.Kind)
        {
            case BridgeReportKind.Scheduled:
                if (request.AccessStatus < AccessStatus.Scheduled) request.AccessStatus = AccessStatus.Scheduled;
                break;

            case BridgeReportKind.Registering:
                if (request.AccessStatus < AccessStatus.Registering) request.AccessStatus = AccessStatus.Registering;
                request.AccessMessage = Clean(report.Message, 500);
                break;

            case BridgeReportKind.Registered:
                if (request.AccessStatus is AccessStatus.Registered or AccessStatus.Revoked) break; // reconfirmação
                request.AccessStatus = AccessStatus.Registered;
                request.AccessMessage = null;
                if (request.Origin == RequestOrigin.Portaria && request.Status == RequestStatus.Approved)
                {
                    msg = AddMessage(request.OfficeId, null, MessageKind.System,
                        $"Face de {name} cadastrada na catraca. Pode subir.", request.Id);
                    push = new PushNotice(request.OfficeId, PushAudience.Portaria,
                        $"{name} pode subir", $"Catraca liberada — {officeName}.", $"req-{request.Id}", false, true);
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
                    $"Falha no cadastro de {name}", request.AccessMessage, $"req-{request.Id}", true, true);
                break;

            case BridgeReportKind.Revoked:
                request.AccessStatus = AccessStatus.Revoked;
                break;

            case BridgeReportKind.Entered:
                if (request.EnteredAtUtc is not null) break;
                request.EnteredAtUtc = at;
                if (request.Person is { } p) p.LastVisitAtUtc = at;
                var turnstileIn = await TurnstileNameAsync(report);
                AddEvent(request, TurnstileDirection.Entry, report.ControllerId, turnstileIn, at);
                var whereIn = turnstileIn is null ? "" : $" ({turnstileIn})";
                var tail = request.Rule == AccessRule.ExitRelease
                    ? " A saída fica bloqueada até o consultório liberar."
                    : "";
                msg = AddMessage(request.OfficeId, null, MessageKind.System,
                    $"{name} entrou às {Local(at):HH:mm}{whereIn}.{tail}", request.Id);
                push = new PushNotice(request.OfficeId, PushAudience.Office,
                    $"{name} entrou", $"Passou pela catraca às {Local(at):HH:mm}.", $"req-{request.Id}", false, false);
                break;

            case BridgeReportKind.Exited:
                if (request.ExitedAtUtc is not null) break;
                request.ExitedAtUtc = at;
                request.AccessStatus = AccessStatus.Revoked; // a Ponte já tirou a face das leitoras
                var turnstileOut = await TurnstileNameAsync(report);
                AddEvent(request, TurnstileDirection.Exit, report.ControllerId, turnstileOut, at);
                var whereOut = turnstileOut is null ? "" : $" ({turnstileOut})";
                msg = AddMessage(request.OfficeId, null, MessageKind.System,
                    $"{name} saiu às {Local(at):HH:mm}{whereOut}. Acesso encerrado.", request.Id);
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
    public static BridgeCommand BuildCommand(OutboxCommand cmd, AccessRequest r, IReadOnlyList<Turnstile> turnstiles) => new(
        cmd.Id, cmd.Type, r.Id, r.VisitorName,
        r.Document is { Length: 11 } d ? Cpf.Format(d) : r.Document,
        Mapping.Utc(r.ValidFromUtc), Mapping.Utc(r.ValidUntilUtc),
        HasPhoto: r.Person?.PhotoUpdatedAtUtc is not null,
        Notes: $"Portaria · {r.Office?.Name}" + (r.Origin == RequestOrigin.PreRegistration ? " · pré-cadastro" : ""),
        Rule: r.Rule,
        EntryControllerIds: turnstiles.Where(t => t.Active && t.Direction == TurnstileDirection.Entry).Select(t => t.Id).ToArray(),
        ExitControllerIds: turnstiles.Where(t => t.Active && t.Direction == TurnstileDirection.Exit).Select(t => t.Id).ToArray(),
        ExitAllowed: r.ExitReleasedAtUtc is not null);

    // ------------------------------------------------------------------ rotinas

    /// <summary>Expira pedidos sem resposta e aplica a retenção do cadastro de pessoas (se configurada).</summary>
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
            Touch(r);
            var msg = AddMessage(r.OfficeId, null, MessageKind.System, text, r.Id);
            await db.SaveChangesAsync(ct);
            await PublishAsync(r, msg);
            changed++;
        }

        // Retenção opcional (LGPD): quem não volta há N meses tem o cadastro e a foto apagados.
        if (_o.PeopleRetentionMonths > 0)
        {
            var limit = Now.AddMonths(-_o.PeopleRetentionMonths);
            var idle = await db.People
                .Where(p => (p.LastVisitAtUtc ?? p.CreatedAtUtc) < limit)
                .Select(p => p.Id).Take(200).ToListAsync(ct);
            foreach (var id in idle)
            {
                if (await PeopleRules.EraseAsync(db, id, ct)) changed++;
            }
        }

        // Relatórios processados só servem para deduplicar reenvios recentes.
        var reportLimit = Now.AddDays(-7);
        await db.ProcessedReports.Where(p => p.ProcessedAtUtc < reportLimit).ExecuteDeleteAsync(ct);

        await db.SaveChangesAsync(ct);
        return changed;
    }

    // ------------------------------------------------------------------ auxiliares

    private AccessRequest NewRequest(Office office, Person person, RequestOrigin origin, ClaimsPrincipal user, string? notes) => new()
    {
        OfficeId = office.Id,
        Office = office,
        Origin = origin,
        PersonId = person.Id,
        Person = person,
        Rule = office.Rule,
        VisitorName = person.Name,
        Document = person.Cpf,
        Phone = person.Phone,
        Notes = Clean(notes, 500),
        CreatedByUserId = user.Id(),
        CreatedByName = user.Name(),
        CreatedAtUtc = Now,
    };

    private void Enqueue(AccessRequest request, BridgeCommandType type)
    {
        db.Outbox.Add(new OutboxCommand { AccessRequestId = request.Id, Type = type, CreatedAtUtc = Now });
        if (type == BridgeCommandType.RegisterVisitor)
        {
            request.AccessStatus = AccessStatus.Queued;
            request.AccessMessage = null;
        }
    }

    private void AddEvent(AccessRequest r, TurnstileDirection direction, Guid? turnstileId, string? turnstileName, DateTime at) =>
        db.AccessEvents.Add(new AccessEvent
        {
            PersonId = r.PersonId,
            AccessRequestId = r.Id,
            OfficeId = r.OfficeId,
            Direction = direction,
            TurnstileId = turnstileId,
            TurnstileName = turnstileName,
            OccurredAtUtc = at,
        });

    private async Task<string?> TurnstileNameAsync(BridgeReport report)
    {
        if (report.ControllerId is { } id && await db.Turnstiles.FindAsync(id) is { } t) return t.Name;
        return string.IsNullOrWhiteSpace(report.Where) ? null : report.Where;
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
        if (request.Person is null && request.PersonId is { } pid)
            request.Person = await db.People.FindAsync(pid);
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

    private void Touch(AccessRequest r)
    {
        r.UpdatedAtUtc = Now;
        r.Version = Guid.NewGuid();
    }

    private async Task<AccessRequest> LoadAsync(Guid id, CancellationToken ct) =>
        await db.AccessRequests.Include(r => r.Office).Include(r => r.Person).FirstOrDefaultAsync(r => r.Id == id, ct)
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
        var request = await db.AccessRequests.Include(r => r.Office).Include(r => r.Person)
            .FirstOrDefaultAsync(r => r.SelfieToken == token && r.Status == RequestStatus.AwaitingPhoto, ct);
        if (request is null || request.ValidUntilUtc < Now) throw BusinessException.NotFound("Link inválido, vencido ou já usado.");
        return request;
    }

    internal static string RequireName(string? name)
    {
        var n = Clean(name, 120);
        if (n is null || n.Length < 3) throw BusinessException.BadRequest("Informe o nome completo.");
        return n;
    }

    internal static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return v.Length > max ? v[..max] : v;
    }

    internal static bool IsUniqueViolation(DbUpdateException ex)
    {
        var text = ex.InnerException?.Message ?? "";
        return text.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) || text.Contains("23505");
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

    internal static DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Brasilia);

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

/// <summary>Regras do cadastro de pessoas usadas por mais de um lugar.</summary>
public static class PeopleRules
{
    /// <summary>
    /// Apaga o cadastro (LGPD: eliminação a pedido ou por retenção). Os pedidos antigos ficam,
    /// sem nome nem CPF, para o histórico do consultório não ter buracos. Retorna false se a
    /// pessoa tem acesso em andamento (dentro do prédio ou com liberação vigente).
    /// </summary>
    public static async Task<bool> EraseAsync(PortalDbContext db, Guid personId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var active = await db.AccessRequests.AnyAsync(r => r.PersonId == personId
            && (r.Status == RequestStatus.Pending || r.Status == RequestStatus.AwaitingPhoto
                || (r.Status == RequestStatus.Approved && r.ExitedAtUtc == null && r.ValidUntilUtc > now)), ct);
        if (active) return false;

        var requests = await db.AccessRequests.Where(r => r.PersonId == personId).ToListAsync(ct);
        // As mensagens automáticas do chat citam o nome ("Fulano entrou às 14:32"): tira também.
        var ids = requests.Select(r => r.Id).ToList();
        var messages = await db.Messages.Where(m => m.AccessRequestId != null && ids.Contains(m.AccessRequestId.Value)).ToListAsync(ct);
        foreach (var m in messages)
        {
            var name = requests.First(r => r.Id == m.AccessRequestId).VisitorName;
            if (name.Length > 0) m.Body = m.Body.Replace(name, "(cadastro apagado)");
        }
        foreach (var r in requests)
        {
            r.VisitorName = "(cadastro apagado)";
            r.Document = null;
            r.Phone = null;
            r.PersonId = null;
            r.Version = Guid.NewGuid();
        }
        await db.AccessEvents.Where(e => e.PersonId == personId).ExecuteUpdateAsync(s => s.SetProperty(e => e.PersonId, (Guid?)null), ct);
        var person = await db.People.FindAsync([personId], ct);
        if (person is not null) db.People.Remove(person);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
