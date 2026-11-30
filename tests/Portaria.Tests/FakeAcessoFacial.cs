using Portaria.Bridge;
using Portaria.Shared;

namespace Portaria.Tests;

/// <summary>Servidor facial falso: guarda o que a Ponte pediu e responde o que o teste mandar.</summary>
public sealed class FakeAcessoFacial : IAcessoFacial
{
    public readonly Dictionary<Guid, (string Name, DateTime ValidUntil, IReadOnlyList<Guid> Controllers)> Visitors = new();
    /// <summary>Leitoras atuais de cada visitante (muda com SetVisitorControllers).</summary>
    public readonly Dictionary<Guid, IReadOnlyList<Guid>> CurrentControllers = new();
    public readonly Dictionary<Guid, RemoteTurnstile> Readers = new();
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
        CurrentControllers[id] = controllerIds.ToList();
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


    public Task SetVisitorControllersAsync(Guid visitorId, IReadOnlyList<Guid> controllerIds, CancellationToken ct)
    {
        if (Down) throw new HttpRequestException("Connection refused");
        CurrentControllers[visitorId] = controllerIds.ToList();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RemoteTurnstile>> ListTurnstilesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RemoteTurnstile>>(Readers.Values.ToList());

    public Task<RemoteTurnstile> SaveTurnstileAsync(SaveTurnstileRequest r, CancellationToken ct)
    {
        if (RejectWith is { } msg) throw new AcessoFacialRejectedException(msg);
        var id = r.Id ?? Guid.NewGuid();
        var t = new RemoteTurnstile(id, r.Name, r.IpAddress, r.Port, r.SerialNumber, true, DateTime.UtcNow, null);
        Readers[id] = t;
        return Task.FromResult(t);
    }

    public Task DeleteTurnstileAsync(Guid id, CancellationToken ct) { Readers.Remove(id); return Task.CompletedTask; }

    public Task<string> TestTurnstileAsync(Guid id, CancellationToken ct) => Task.FromResult("Leitora respondeu.");
}
