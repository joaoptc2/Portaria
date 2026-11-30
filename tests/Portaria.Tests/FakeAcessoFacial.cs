using Portaria.Bridge;

namespace Portaria.Tests;

/// <summary>Servidor facial falso: guarda o que a Ponte pediu e responde o que o teste mandar.</summary>
public sealed class FakeAcessoFacial : IAcessoFacial
{
    public readonly Dictionary<Guid, (string Name, DateTime ValidUntil, IReadOnlyList<Guid> Controllers)> Visitors = new();
    public readonly List<Guid> Revoked = new();
    public string NextOverall = "synced";
    public string? NextError;
    public string? RejectWith;
    public bool Down;
    public readonly Dictionary<Guid, List<RemoteEntry>> Entries = new();

    public Task<Guid> CreateVisitorAsync(string name, string? document, string? notes, DateTime validUntilUtc,
        IReadOnlyList<Guid> controllerIds, byte[] photo, string contentType, CancellationToken ct)
    {
        if (Down) throw new HttpRequestException("Connection refused");
        if (RejectWith is { } r) throw new AcessoFacialRejectedException(r);
        var id = Guid.NewGuid();
        Visitors[id] = (name, validUntilUtc, controllerIds);
        return Task.FromResult(id);
    }

    public Task<RemoteVisitorStatus?> GetStatusAsync(Guid visitorId, CancellationToken ct) =>
        Task.FromResult<RemoteVisitorStatus?>(Revoked.Contains(visitorId)
            ? new RemoteVisitorStatus("revoked", null)
            : new RemoteVisitorStatus(NextOverall, NextError));

    public Task<IReadOnlyList<RemoteEntry>> GetEntriesAsync(Guid visitorId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RemoteEntry>>(Entries.TryGetValue(visitorId, out var e) ? e : []);

    public Task RevokeAsync(Guid visitorId, CancellationToken ct)
    {
        if (Down) throw new HttpRequestException("Connection refused");
        Revoked.Add(visitorId);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RemoteController>> ListControllersAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RemoteController>>([]);
}
