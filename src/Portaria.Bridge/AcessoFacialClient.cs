using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Portaria.Shared;

namespace Portaria.Bridge;

/// <summary>O AcessoFacial recusou o pedido (ex.: foto inválida, porta inexistente). Não adianta repetir.</summary>
public sealed class AcessoFacialRejectedException(string message) : Exception(message);

public sealed record RemoteVisitorStatus(string Overall, string? Error);
public sealed record RemoteEntry(DateTime TimestampUtc, Guid ControllerId, string? ControllerName);

public interface IAcessoFacial
{
    Task<Guid> CreateVisitorAsync(string name, string? document, string? notes, DateTime validUntilUtc,
        IReadOnlyList<Guid> controllerIds, byte[] photo, string contentType, CancellationToken ct);
    Task<RemoteVisitorStatus?> GetStatusAsync(Guid visitorId, CancellationToken ct);
    Task<IReadOnlyList<RemoteEntry>> GetEntriesAsync(Guid visitorId, CancellationToken ct);
    Task RevokeAsync(Guid visitorId, CancellationToken ct);
    /// <summary>Troca as leitoras em que o visitante tem face (regras de entrada/saída).</summary>
    Task SetVisitorControllersAsync(Guid visitorId, IReadOnlyList<Guid> controllerIds, CancellationToken ct);

    // Gestão das leitoras (tela de Catracas do Portal). Exige usuário Operator/Admin no AcessoFacial.
    Task<IReadOnlyList<RemoteTurnstile>> ListTurnstilesAsync(CancellationToken ct);
    Task<RemoteTurnstile> SaveTurnstileAsync(SaveTurnstileRequest request, CancellationToken ct);
    Task DeleteTurnstileAsync(Guid id, CancellationToken ct);
    Task<string> TestTurnstileAsync(Guid id, CancellationToken ct);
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

    public async Task SetVisitorControllersAsync(Guid visitorId, IReadOnlyList<Guid> controllerIds, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Put, $"api/portaria/visitors/{visitorId}/controllers")
        {
            Content = JsonContent.Create(new { controllerIds }, options: Json),
        }, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict) return; // já revogado: nada a fazer
        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new AcessoFacialRejectedException(await ReadErrorAsync(response, ct));
        response.EnsureSuccessStatusCode();
    }

    public async Task<IReadOnlyList<RemoteTurnstile>> ListTurnstilesAsync(CancellationToken ct)
    {
        using var list = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, "api/controllers"), ct);
        await EnsureOkAsync(list, ct);
        var controllers = await list.Content.ReadFromJsonAsync<List<ControllerDto>>(Json, ct) ?? [];

        using var status = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, "api/controllers/status"), ct);
        var byId = new Dictionary<Guid, ControllerStatusRow>();
        if (status.IsSuccessStatusCode)
        {
            var panel = await status.Content.ReadFromJsonAsync<StatusPanelDto>(Json, ct);
            foreach (var row in panel?.Controllers ?? []) byId[row.Id] = row;
        }
        return controllers.Select(c =>
        {
            byId.TryGetValue(c.Id, out var st);
            return new RemoteTurnstile(c.Id, c.Name, c.IpAddress, c.Port, c.SerialNumber,
                st?.Online ?? false, st?.LastSeenUtc, st?.LastReachError);
        }).ToList();
    }

    public async Task<RemoteTurnstile> SaveTurnstileAsync(SaveTurnstileRequest r, CancellationToken ct)
    {
        Guid id;
        if (r.Id is null)
        {
            using var created = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "api/controllers")
            {
                Content = JsonContent.Create(new
                {
                    name = r.Name, ipAddress = r.IpAddress, serialNumber = r.SerialNumber, port = r.Port,
                    communicationPassword = string.IsNullOrEmpty(r.Password) ? null : r.Password,
                }, options: Json),
            }, ct);
            await EnsureOkAsync(created, ct);
            id = (await created.Content.ReadFromJsonAsync<CreatedDto>(Json, ct))!.Id;
        }
        else
        {
            // O PUT do AcessoFacial pede o cadastro inteiro: lê o atual, troca só o que o Portal edita.
            id = r.Id.Value;
            using var current = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"api/controllers/{id}"), ct);
            if (current.StatusCode == HttpStatusCode.NotFound)
                throw new AcessoFacialRejectedException("Essa leitora não existe mais no AcessoFacial.");
            await EnsureOkAsync(current, ct);
            var body = (await current.Content.ReadFromJsonAsync<JsonObject>(Json, ct))!;
            body["name"] = r.Name;
            body["ipAddress"] = r.IpAddress;
            body["port"] = r.Port;
            body["serialNumber"] = r.SerialNumber;
            body["communicationPassword"] = string.IsNullOrEmpty(r.Password) ? null : r.Password;
            using var updated = await SendAsync(() => new HttpRequestMessage(HttpMethod.Put, $"api/controllers/{id}")
            {
                Content = JsonContent.Create(body, options: Json),
            }, ct);
            await EnsureOkAsync(updated, ct);
        }
        return (await ListTurnstilesAsync(ct)).FirstOrDefault(t => t.Id == id)
               ?? new RemoteTurnstile(id, r.Name, r.IpAddress, r.Port, r.SerialNumber, false, null, null);
    }

    public async Task DeleteTurnstileAsync(Guid id, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, $"api/controllers/{id}"), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return;
        await EnsureOkAsync(response, ct);
    }

    public async Task<string> TestTurnstileAsync(Guid id, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, $"api/controllers/{id}/test-connection"), ct);
        if ((int)response.StatusCode == 502)
            throw new AcessoFacialRejectedException("A leitora não respondeu: " + await ReadErrorAsync(response, ct));
        await EnsureOkAsync(response, ct);
        var result = await response.Content.ReadFromJsonAsync<TestDto>(Json, ct);
        return result is { MatchesRegistered: true }
            ? $"Leitora respondeu. Número de série confere ({result.ReportedSerialNumber})."
            : $"Leitora respondeu, mas informou o número de série {result?.ReportedSerialNumber}, diferente do cadastrado.";
    }

    /// <summary>Erro 4xx do AcessoFacial vira mensagem para a tela; 401/403 = usuário da Ponte sem perfil Operator.</summary>
    private static async Task EnsureOkAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new AcessoFacialRejectedException("O usuário da Ponte no AcessoFacial não tem permissão para gerenciar leitoras (precisa do perfil Operator ou Admin).");
        if ((int)response.StatusCode is >= 400 and < 500)
            throw new AcessoFacialRejectedException(await ReadErrorAsync(response, ct));
        response.EnsureSuccessStatusCode();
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
    private sealed record ControllerDto(Guid Id, string Name, string IpAddress, int Port, string SerialNumber);
    private sealed record StatusPanelDto(List<ControllerStatusRow>? Controllers);
    private sealed record ControllerStatusRow(Guid Id, bool Online, DateTime? LastSeenUtc, string? LastReachError);
    private sealed record TestDto(string? ReportedSerialNumber, bool MatchesRegistered);
}
