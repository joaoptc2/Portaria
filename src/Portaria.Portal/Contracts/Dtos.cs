using Portaria.Portal.Domain;
using Portaria.Portal.Services;
using Portaria.Shared;

namespace Portaria.Portal.Contracts;

public sealed record LoginRequest(string? Username, string? Password);

public sealed record MeDto(Guid Id, string Username, string DisplayName, string Role, Guid? OfficeId, string? OfficeName, string BuildingName);

public sealed record LoginResponse(string Token, MeDto User);

public sealed record OfficeDto(Guid Id, string Name, string? Floor, string? Room, bool Active, string Rule);

public sealed record SaveOfficeRequest(string? Name, string? Floor, string? Room, bool Active = true, string? Rule = null);

public sealed record UserDto(Guid Id, string Username, string DisplayName, string Role, Guid? OfficeId, string? OfficeName, bool Active);

public sealed record SaveUserRequest(string? Username, string? DisplayName, string? Role, Guid? OfficeId, string? Password, bool Active = true);

public sealed record ConversationDto(
    Guid OfficeId, string OfficeName, string? Floor, string? Room,
    MessageDto? LastMessage, int Unread, int PendingRequests);

public sealed record MessageDto(
    long Id, Guid OfficeId, string Kind, string Body,
    Guid? SenderUserId, string? SenderName, string? SenderRole,
    Guid? AccessRequestId, DateTime CreatedAtUtc);

public sealed record MessagesPage(IReadOnlyList<MessageDto> Messages, IReadOnlyList<AccessRequestDto> Requests, bool HasMore);

public sealed record SendMessageRequest(string? Body);

public sealed record DecisionRequest(string? Note);

public sealed record AccessRequestDto(
    Guid Id, Guid OfficeId, string OfficeName, string? Floor, string? Room,
    string Origin, string Status,
    string VisitorName, string? Document, string? Phone, string? Notes,
    bool HasPhoto,
    DateTime ValidFromUtc, DateTime ValidUntilUtc,
    string? CreatedByName, DateTime CreatedAtUtc,
    string? DecidedByName, DateTime? DecidedAtUtc, string? DecisionNote,
    string AccessStatus, string? AccessMessage, DateTime? EnteredAtUtc,
    string? SelfiePath,
    string Rule, DateTime? ExitReleasedAtUtc, string? ExitReleasedByName, DateTime? ExitedAtUtc);

/// <summary>
/// Resultado da busca por CPF (portaria e consultório). Só a pessoa daquele CPF, com a foto em
/// miniatura para conferir o rosto — nunca uma lista.
/// </summary>
public sealed record PersonLookupDto(Guid Id, string Cpf, string Name, string? Phone, string? PhotoDataUrl, DateTime? LastVisitAtUtc);

/// <summary>Administração: linha da lista de pessoas.</summary>
public sealed record PersonRowDto(Guid Id, string Cpf, string Name, string? Phone, bool HasPhoto, DateTime CreatedAtUtc, DateTime? LastVisitAtUtc, int Visits);

public sealed record PersonVisitDto(
    Guid RequestId, string OfficeName, string Origin, string Status, DateTime CreatedAtUtc,
    DateTime? EnteredAtUtc, DateTime? ExitedAtUtc, string? CreatedByName, string? DecidedByName);

public sealed record AccessEventDto(string Direction, string? TurnstileName, string OfficeName, DateTime OccurredAtUtc);

public sealed record PersonDetailDto(
    Guid Id, string Cpf, string Name, string? Phone, bool HasPhoto, DateTime? PhotoUpdatedAtUtc, DateTime? ConsentAtUtc,
    DateTime CreatedAtUtc, string? CreatedByName, DateTime? LastVisitAtUtc,
    IReadOnlyList<PersonVisitDto> Visits, IReadOnlyList<AccessEventDto> Events);

public sealed record SavePersonRequest(string? Name, string? Phone);

public sealed record PeoplePage(IReadOnlyList<PersonRowDto> Items, int Total);

/// <summary>Catraca no Portal + o que a Ponte informou do AcessoFacial (se estiver conectada).</summary>
public sealed record TurnstileDto(
    Guid Id, string Name, string Direction, bool Active,
    string? IpAddress, int? Port, string? SerialNumber, bool? Online, DateTime? LastSeenUtc, string? LastError);

public sealed record TurnstilesPage(bool BridgeOnline, string? BridgeError, IReadOnlyList<TurnstileDto> Items, IReadOnlyList<RemoteTurnstile> Unlinked);

public sealed record SaveTurnstileDto(string? Name, string? IpAddress, int Port, string? SerialNumber, string? Password, string? Direction, bool Active = true);

public sealed record LinkTurnstileDto(Guid Id, string? Name, string? Direction);

public sealed record SelfieInfoDto(string BuildingName, string OfficeName, string VisitorName, DateTime ValidFromUtc, DateTime ValidUntilUtc);

public sealed record PushSubscribeRequest(string? Endpoint, PushKeys? Keys);
public sealed record PushKeys(string? P256dh, string? Auth);

public sealed record BridgeStatusDto(bool Connected, DateTime? LastSeenUtc, int PendingCommands);

public static class Mapping
{
    public static OfficeDto ToDto(this Office o) => new(o.Id, o.Name, o.Floor, o.Room, o.Active, o.Rule.ToString());

    public static UserDto ToDto(this AppUser u) =>
        new(u.Id, u.Username, u.DisplayName, u.Role.ToString(), u.OfficeId, u.Office?.Name, u.Active);

    public static MessageDto ToDto(this Message m) => new(
        m.Id, m.OfficeId, m.Kind.ToString(), m.Body,
        m.SenderUserId, m.Sender?.DisplayName, m.Sender?.Role.ToString(),
        m.AccessRequestId, DateTime.SpecifyKind(m.CreatedAtUtc, DateTimeKind.Utc));

    public static AccessRequestDto ToDto(this AccessRequest r) => new(
        r.Id, r.OfficeId, r.Office?.Name ?? "", r.Office?.Floor, r.Office?.Room,
        r.Origin.ToString(), r.Status.ToString(),
        // CPF sempre mascarado no pedido; o número inteiro só aparece no cadastro (administração).
        r.VisitorName, r.Document is { Length: 11 } d ? Cpf.Mask(d) : r.Document, r.Phone, r.Notes,
        r.Person?.PhotoUpdatedAtUtc is not null,
        Utc(r.ValidFromUtc), Utc(r.ValidUntilUtc),
        r.CreatedByName, Utc(r.CreatedAtUtc),
        r.DecidedByName, Utc(r.DecidedAtUtc), r.DecisionNote,
        r.AccessStatus.ToString(), r.AccessMessage, Utc(r.EnteredAtUtc),
        r.SelfieToken is null ? null : $"/selfie/{r.SelfieToken}",
        r.Rule.ToString(), Utc(r.ExitReleasedAtUtc), r.ExitReleasedByName, Utc(r.ExitedAtUtc));

    /// <summary>O SQLite devolve DateTime sem Kind; o JSON precisa do "Z" para o navegador converter certo.</summary>
    public static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    public static DateTime? Utc(DateTime? d) => d is { } v ? Utc(v) : null;
}
