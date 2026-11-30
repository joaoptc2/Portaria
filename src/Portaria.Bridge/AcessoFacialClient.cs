using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Portaria.Bridge;

/// <summary>O AcessoFacial recusou o pedido (ex.: foto inválida, porta inexistente). Não adianta repetir.</summary>
public sealed class AcessoFacialRejectedException(string message) : Exception(message);

public sealed record RemoteVisitorStatus(string Overall, string? Error);
public sealed record RemoteEntry(DateTime TimestampUtc, Guid ControllerId, string? ControllerName);
public sealed record RemoteController(Guid Id, string Name);

public interface IAcessoFacial
{
    Task<Guid> CreateVisitorAsync(string name, string? document, string? notes, DateTime validUntilUtc,
        IReadOnlyList<Guid> controllerIds, byte[] photo, string contentType, CancellationToken ct);
    Task<RemoteVisitorStatus?> GetStatusAsync(Guid visitorId, CancellationToken ct);
    Task<IReadOnlyList<RemoteEntry>> GetEntriesAsync(Guid visitorId, CancellationToken ct);
    Task RevokeAsync(Guid visitorId, CancellationToken ct);
    Task<IReadOnlyList<RemoteController>> ListControllersAsync(CancellationToken ct);
}

/// <summary>
/// Cliente da API do AcessoFacial (rotas api/portaria/visitors — ver o patch em
/// docs/acessofacial-portaria.patch). Faz login com um usuário de sistema e renova o token
/// sozinho quando ele expira (HTTP 401).
/// </summary>
public sealed class AcessoFacialClient(HttpClient http, IOptions<AcessoFacialSettings> options, ILogger<AcessoFacialClient> logger) : IAcessoFacial
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly AcessoFacialSettings _o = options.Value;
    private readonly SemaphoreSlim _loginGate = new(1, 1);
    private string? _token;

    public async Task<Guid> CreateVisitorAsync(string name, string? document, string? notes, DateTime validUntilUtc,
        IReadOnlyList<Guid> controllerIds, byte[] photo, string contentType, CancellationToken ct)
    {
        using var response = await SendAsync(() =>
        {
            var form = new MultipartFormDataContent
            {
                { new StringContent(name), "Name" },
                { new StringContent(DateTime.SpecifyKind(validUntilUtc, DateTimeKind.Utc).ToString("O")), "ValidUntil" },
            };
            foreach (var id in controllerIds) form.Add(new StringContent(id.ToString()), "ControllerIds");
            if (!string.IsNullOrWhiteSpace(document)) form.Add(new StringContent(document), "Document");
            if (!string.IsNullOrWhiteSpace(notes)) form.Add(new StringContent(notes), "Notes");
            var file = new ByteArrayContent(photo);
            file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            form.Add(file, "facePhoto", contentType switch { "image/png" => "face.png", "image/webp" => "face.webp", _ => "face.jpg" });
            return new HttpRequestMessage(HttpMethod.Post, "api/portaria/visitors") { Content = form };
        }, ct);

        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new AcessoFacialRejectedException(await ReadErrorAsync(response, ct));
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<CreatedDto>(Json, ct);
        return created!.Id;
    }

    public async Task<RemoteVisitorStatus?> GetStatusAsync(Guid visitorId, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"api/portaria/visitors/{visitorId}/status"), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var dto = await response.Content.ReadFromJsonAsync<StatusDto>(Json, ct);
        var error = dto!.Controllers?.Select(c => c.LastError).FirstOrDefault(e => !string.IsNullOrWhiteSpace(e));
        return new RemoteVisitorStatus(dto.Overall ?? "pending", error);
    }

    public async Task<IReadOnlyList<RemoteEntry>> GetEntriesAsync(Guid visitorId, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"api/portaria/visitors/{visitorId}/entries"), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<RemoteEntry>>(Json, ct) ?? [];
    }

    public async Task RevokeAsync(Guid visitorId, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, $"api/portaria/visitors/{visitorId}"), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return; // já não existe: objetivo cumprido
        response.EnsureSuccessStatusCode();
    }

    public async Task<IReadOnlyList<RemoteController>> ListControllersAsync(CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, "api/portaria/visitors/controllers"), ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<RemoteController>>(Json, ct) ?? [];
    }

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        await EnsureTokenAsync(force: false, ct);
        var request = build();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        var response = await http.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.Unauthorized) return response;

        response.Dispose();
        await EnsureTokenAsync(force: true, ct);
        var retry = build();
        retry.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return await http.SendAsync(retry, ct);
    }

    private async Task EnsureTokenAsync(bool force, CancellationToken ct)
    {
        if (_token is not null && !force) return;
        await _loginGate.WaitAsync(ct);
        try
        {
            if (_token is not null && !force) return;
            using var response = await http.PostAsJsonAsync("api/auth/login", new { username = _o.Username, password = _o.Password }, Json, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new InvalidOperationException("Login da Ponte no AcessoFacial recusado: confira AcessoFacial:Username/Password.");
            response.EnsureSuccessStatusCode();
            _token = (await response.Content.ReadFromJsonAsync<LoginDto>(Json, ct))!.Token;
            logger.LogInformation("Ponte autenticada no AcessoFacial.");
        }
        finally { _loginGate.Release(); }
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = (await response.Content.ReadAsStringAsync(ct)).Trim();
        // O AcessoFacial responde texto puro (BadRequest("...")) ou ProblemDetails.
        if (text.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                foreach (var key in new[] { "detail", "title" })
                    if (doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString()!;
            }
            catch (JsonException) { }
        }
        text = text.Trim('"');
        return string.IsNullOrWhiteSpace(text) ? "O servidor facial recusou o cadastro." : text;
    }

    private sealed record LoginDto(string Token);
    private sealed record CreatedDto(Guid Id);
    private sealed record StatusDto(string? Overall, List<ControllerStatusDto>? Controllers);
    private sealed record ControllerStatusDto(Guid ControllerId, string? State, string? LastError);
}
