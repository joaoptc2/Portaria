using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Portaria.Portal.Contracts;
using Portaria.Portal.Data;

namespace Portaria.Tests;

/// <summary>Portal em memória (SQLite) com admin, um consultório A, um consultório B e a portaria.</summary>
public sealed class PortalFactory : WebApplicationFactory<Portaria.Portal.Auth.JwtService>
{
    public const string BridgeKey = "test-bridge-key";
    // Arquivo temporário (e não ":memory:" com uma conexão só): os serviços em segundo plano usam
    // o banco ao mesmo tempo que as requisições, e uma conexão SQLite não pode ser compartilhada.
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"portal-test-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Jwt:Key", "chave-de-teste-com-mais-de-32-caracteres-123456");
        builder.UseSetting("Bridge:ApiKey", BridgeKey);
        builder.UseSetting("Seed:AdminUsername", "admin");
        builder.UseSetting("Seed:AdminPassword", "admin12345");
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<PortalDbContext>>();
            services.AddDbContext<PortalDbContext>(o => o.UseSqlite($"Data Source={_path};Pooling=False"));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { File.Delete(_path); } catch { }
    }

    public async Task<T> WithDbAsync<T>(Func<PortalDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<PortalDbContext>());
    }
}

internal static class ServiceCollectionExt
{
    public static void RemoveAll<T>(this IServiceCollection s)
    {
        foreach (var d in s.Where(d => d.ServiceType == typeof(T)).ToList()) s.Remove(d);
    }
}

public sealed class Scenario : IAsyncDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static readonly Guid EntryReader = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid ExitReader = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static int _cpfSeed = 100000000;

    /// <summary>Gera um CPF válido diferente a cada chamada.</summary>
    public static string NewCpf()
    {
        var baseDigits = Interlocked.Increment(ref _cpfSeed).ToString("D9");
        int Check(string d)
        {
            var sum = 0;
            for (var i = 0; i < d.Length; i++) sum += (d[i] - '0') * (d.Length + 1 - i);
            var rest = sum % 11;
            return rest < 2 ? 0 : 11 - rest;
        }
        var d1 = Check(baseDigits);
        var d2 = Check(baseDigits + d1);
        return $"{baseDigits}{d1}{d2}";
    }

    public PortalFactory Factory { get; } = new();
    public HttpClient Admin { get; private set; } = null!;
    public HttpClient Portaria { get; private set; } = null!;
    public HttpClient OfficeA { get; private set; } = null!;
    public HttpClient OfficeB { get; private set; } = null!;
    public OfficeDto A { get; private set; } = null!;
    public OfficeDto B { get; private set; } = null!;

    public static async Task<Scenario> CreateAsync()
    {
        var s = new Scenario();
        s.Admin = await s.LoginAsync("admin", "admin12345");
        s.A = await s.CreateOfficeAsync("Clínica Sorriso", "5º andar", "501");
        s.B = await s.CreateOfficeAsync("Dermato Leste", "7º andar", "702");
        await s.CreateUserAsync("portaria1", "Recepção Térreo", "Portaria", null);
        await s.CreateUserAsync("sorriso", "Ana (Sorriso)", "Consultorio", s.A.Id);
        await s.CreateUserAsync("dermato", "Bia (Dermato)", "Consultorio", s.B.Id);
        // Uma leitora de entrada e uma de saída (como no térreo do prédio).
        await s.Factory.WithDbAsync(async db =>
        {
            db.Turnstiles.Add(new global::Portaria.Portal.Domain.Turnstile { Id = EntryReader, Name = "Entrada 1", Direction = global::Portaria.Portal.Domain.TurnstileDirection.Entry });
            db.Turnstiles.Add(new global::Portaria.Portal.Domain.Turnstile { Id = ExitReader, Name = "Saída 1", Direction = global::Portaria.Portal.Domain.TurnstileDirection.Exit });
            return await db.SaveChangesAsync();
        });
        s.Portaria = await s.LoginAsync("portaria1", "senha12345");
        s.OfficeA = await s.LoginAsync("sorriso", "senha12345");
        s.OfficeB = await s.LoginAsync("dermato", "senha12345");
        return s;
    }

    public async Task<HttpClient> LoginAsync(string user, string pass)
    {
        var c = Factory.CreateClient();
        var r = await c.PostAsJsonAsync("/api/auth/login", new { username = user, password = pass });
        r.EnsureSuccessStatusCode();
        var body = await r.Content.ReadFromJsonAsync<LoginResponse>(Json);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body!.Token);
        return c;
    }

    private async Task<OfficeDto> CreateOfficeAsync(string name, string floor, string room)
    {
        var r = await Admin.PostAsJsonAsync("/api/admin/offices", new { name, floor, room, active = true });
        r.EnsureSuccessStatusCode();
        return (await r.Content.ReadFromJsonAsync<OfficeDto>(Json))!;
    }

    private async Task CreateUserAsync(string username, string display, string role, Guid? officeId)
    {
        var r = await Admin.PostAsJsonAsync("/api/admin/users",
            new { username, displayName = display, role, officeId, password = "senha12345", active = true });
        r.EnsureSuccessStatusCode();
    }

    /// <summary>Um "JPEG" que passa na checagem de assinatura do Portal (o rosto é o AcessoFacial que confere).</summary>
    public static byte[] FakeJpeg()
    {
        var bytes = new byte[4096];
        bytes[0] = 0xFF; bytes[1] = 0xD8; bytes[2] = 0xFF; bytes[3] = 0xE0;
        Random.Shared.NextBytes(bytes.AsSpan(4));
        return bytes;
    }

    public static MultipartFormDataContent Form(Dictionary<string, string?> fields, byte[]? photo)
    {
        var f = new MultipartFormDataContent();
        foreach (var (k, v) in fields) if (v is not null) f.Add(new StringContent(v), k);
        if (photo is not null)
        {
            var file = new ByteArrayContent(photo);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            f.Add(file, "photo", "foto.jpg");
        }
        return f;
    }

    public async Task<AccessRequestDto> WalkInAsync(Guid officeId, string name = "João da Silva", string? cpf = null, bool withPhoto = true)
    {
        var r = await Portaria.PostAsync("/api/requests",
            Form(new() { ["officeId"] = officeId.ToString(), ["cpf"] = cpf ?? NewCpf(), ["visitorName"] = name, ["consent"] = "true" },
                withPhoto ? FakeJpeg() : null));
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        return (await r.Content.ReadFromJsonAsync<AccessRequestDto>(Json))!;
    }

    public async Task<AccessRequestDto> GetRequestAsync(HttpClient c, Guid id) =>
        (await c.GetFromJsonAsync<AccessRequestDto>($"/api/requests/{id}", Json))!;

    public async ValueTask DisposeAsync() => await Factory.DisposeAsync();
}
