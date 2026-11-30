using Portaria.Portal.Domain;

namespace Portaria.Portal.Contracts;

public sealed record LoginRequest(string? Username, string? Password);

public sealed record MeDto(Guid Id, string Username, string DisplayName, string Role, Guid? OfficeId, string? OfficeName, string BuildingName);

public sealed record LoginResponse(string Token, MeDto User);

public sealed record OfficeDto(Guid Id, string Name, string? Floor, string? Room, bool Active);

public sealed record SaveOfficeRequest(string? Name, string? Floor, string? Room, bool Active = true);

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
    string? SelfiePath);

public sealed record SelfieInfoDto(string BuildingName, string OfficeName, string VisitorName, DateTime ValidFromUtc, DateTime ValidUntilUtc);

public sealed record PushSubscribeRequest(string? Endpoint, PushKeys? Keys);
public sealed record PushKeys(string? P256dh, string? Auth);

public sealed record BridgeStatusDto(bool Connected, DateTime? LastSeenUtc, int PendingCommands);

public static class Mapping
{
    public static OfficeDto ToDto(this Office o) => new(o.Id, o.Name, o.Floor, o.Room, o.Active);

    public static UserDto ToDto(this AppUser u) =>
        new(u.Id, u.Username, u.DisplayName, u.Role.ToString(), u.OfficeId, u.Office?.Name, u.Active);

    public static MessageDto ToDto(this Message m) => new(
        m.Id, m.OfficeId, m.Kind.ToString(), m.Body,
        m.SenderUserId, m.Sender?.DisplayName, m.Sender?.Role.ToString(),
        m.AccessRequestId, DateTime.SpecifyKind(m.CreatedAtUtc, DateTimeKind.Utc));

    public static AccessRequestDto ToDto(this AccessRequest r) => new(
        r.Id, r.OfficeId, r.Office?.Name ?? "", r.Office?.Floor, r.Office?.Room,
        r.Origin.ToString(), r.Status.ToString(),
        r.VisitorName, r.Document, r.Phone, r.Notes,
        r.Photo is not null,
        Utc(r.ValidFromUtc), Utc(r.ValidUntilUtc),
        r.CreatedByName, Utc(r.CreatedAtUtc),
        r.DecidedByName, Utc(r.DecidedAtUtc), r.DecisionNote,
        r.AccessStatus.ToString(), r.AccessMessage, Utc(r.EnteredAtUtc),
        r.SelfieToken is null ? null : $"/selfie/{r.SelfieToken}");

    /// <summary>O SQLite devolve DateTime sem Kind; o JSON precisa do "Z" para o navegador converter certo.</summary>
    public static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    public static DateTime? Utc(DateTime? d) => d is { } v ? Utc(v) : null;
}
