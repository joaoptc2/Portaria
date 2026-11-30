using System.Security.Claims;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Portaria.Portal;
using Portaria.Portal.Auth;
using Portaria.Portal.Data;
using Portaria.Portal.Domain;
using Portaria.Portal.Endpoints;
using Portaria.Portal.Realtime;
using Portaria.Portal.Services;
using Portaria.Shared;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.Configure<PortalOptions>(config.GetSection(PortalOptions.Section));
builder.Services.Configure<JwtOptions>(config.GetSection(JwtOptions.Section));
builder.Services.Configure<BridgeOptions>(config.GetSection(BridgeOptions.Section));
builder.Services.Configure<SeedOptions>(config.GetSection(SeedOptions.Section));
builder.Services.Configure<PushOptions>(config.GetSection(PushOptions.Section));

// ---------------------------------------------------------------- banco
// Produção: PostgreSQL (com migrações). Desenvolvimento/testes: SQLite (arquivo ou memória).
var provider = config["Database:Provider"] ?? "Sqlite";
var connection = config.GetConnectionString("Default") ?? "Data Source=portaria.db";
builder.Services.AddDbContext<PortalDbContext>(o =>
{
    if (provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase)) o.UseNpgsql(connection);
    else o.UseSqlite(connection);
});

// ---------------------------------------------------------------- autenticação
var jwt = config.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
if (jwt.Key.Length < 32)
    throw new InvalidOperationException("Configure Jwt:Key com pelo menos 32 caracteres (variável de ambiente Jwt__Key).");

builder.Services.AddMemoryCache();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = jwt.Issuer,
        ValidAudience = jwt.Issuer,
        IssuerSigningKey = JwtService.SigningKey(jwt.Key),
        NameClaimType = ClaimTypes.Name,
        RoleClaimType = ClaimTypes.Role,
        ClockSkew = TimeSpan.FromMinutes(1),
    };
    o.Events = new JwtBearerEvents
    {
        // WebSocket do navegador não manda cabeçalho: o token do hub vem na query.
        OnMessageReceived = ctx =>
        {
            var token = ctx.Request.Query["access_token"];
            if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs/chat"))
                ctx.Token = token;
            return Task.CompletedTask;
        },
        // Token de usuário desativado ou com senha trocada deixa de valer (cache de 30 s).
        OnTokenValidated = async ctx =>
        {
            var uid = ctx.Principal?.FindFirst(Claims.UserId)?.Value;
            var stamp = ctx.Principal?.FindFirst(Claims.Stamp)?.Value;
            var cache = ctx.HttpContext.RequestServices.GetRequiredService<IMemoryCache>();
            var current = await cache.GetOrCreateAsync($"stamp:{uid}", async e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
                var db = ctx.HttpContext.RequestServices.GetRequiredService<PortalDbContext>();
                return Guid.TryParse(uid, out var id)
                    ? await db.Users.Where(u => u.Id == id && u.Active).Select(u => (Guid?)u.SecurityStamp).FirstOrDefaultAsync()
                    : null;
            });
            if (current is null || current.ToString() != stamp) ctx.Fail("Sessão encerrada.");
        },
    };
});
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Admin, p => p.RequireRole(nameof(UserRole.Admin)))
    .AddPolicy(Policies.Portaria, p => p.RequireRole(nameof(UserRole.Portaria), nameof(UserRole.Admin)))
    .AddPolicy(Policies.Consultorio, p => p.RequireRole(nameof(UserRole.Consultorio)));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
    // Busca por CPF: por usuário logado, para ninguém varrer CPFs pelo app.
    var cpfPerMinute = config.GetSection(PortalOptions.Section).Get<PortalOptions>()?.CpfLookupsPerMinute ?? 20;
    o.AddPolicy("cpf", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst(Claims.UserId)?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = cpfPerMinute, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("public", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
});

// ---------------------------------------------------------------- serviços
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<JwtService>();
builder.Services.AddSingleton<BridgeConnectionTracker>();
builder.Services.AddSingleton(Channel.CreateBounded<PushNotice>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest }));
builder.Services.AddSingleton<Notifier>();
builder.Services.AddSingleton<VapidKeys>();
builder.Services.AddSingleton<PushSender>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PushSender>());
builder.Services.AddSingleton<BridgeRpcClient>();
builder.Services.AddSingleton<BridgeDispatcher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BridgeDispatcher>());
builder.Services.AddHostedService<HousekeepingService>();
builder.Services.AddScoped<AccessRequestService>();
builder.Services.AddProblemDetails();
builder.Services.AddSignalR(o =>
{
    o.KeepAliveInterval = TimeSpan.FromSeconds(15);
    o.ClientTimeoutInterval = TimeSpan.FromSeconds(40);
});
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // Atrás do proxy reverso (nginx/Caddy) da VPS.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

// ---------------------------------------------------------------- banco + primeiro admin
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PortalDbContext>();
    if (db.Database.IsNpgsql()) await db.Database.MigrateAsync();
    else await db.Database.EnsureCreatedAsync();

    var seed = scope.ServiceProvider.GetRequiredService<IOptions<SeedOptions>>().Value;
    if (!await db.Users.AnyAsync() && !string.IsNullOrWhiteSpace(seed.AdminUsername) && !string.IsNullOrEmpty(seed.AdminPassword))
    {
        var admin = new AppUser { Username = seed.AdminUsername.Trim().ToLowerInvariant(), DisplayName = "Administrador", Role = UserRole.Admin };
        admin.PasswordHash = Passwords.Hash(admin, seed.AdminPassword);
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        app.Logger.LogWarning("Administrador inicial '{User}' criado. Troque a senha no primeiro acesso.", admin.Username);
    }
}

var pushSubject = app.Services.GetRequiredService<IOptions<PushOptions>>().Value.Subject;
if (pushSubject.Contains("localhost", StringComparison.OrdinalIgnoreCase))
    app.Logger.LogWarning("Push:Subject = {Subject}. O push do iPhone (Apple) recusa esse valor: use um e-mail real, ex.: mailto:ti@seupredio.com.br.", pushSubject);

if (string.IsNullOrEmpty(app.Services.GetRequiredService<IOptions<BridgeOptions>>().Value.ApiKey))
    app.Logger.LogWarning("Bridge:ApiKey não configurada — a Ponte não conseguirá conectar.");

app.UseForwardedHeaders();
app.UseExceptionHandler(e => e.Run(async ctx =>
{
    var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (status, detail) = ex switch
    {
        BusinessException be => (be.Status, be.Message),
        BadHttpRequestException bh => (bh.StatusCode, "Requisição inválida."),
        _ => (500, "Erro inesperado. Tente de novo; se continuar, avise a administração."),
    };
    ctx.Response.StatusCode = status;
    await Results.Problem(detail, statusCode: status).ExecuteAsync(ctx);
}));

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        // O service worker e o manifesto precisam ser sempre revalidados, senão o app não atualiza.
        var name = ctx.File.Name;
        if (name is "sw.js" or "index.html" or "manifest.webmanifest")
            ctx.Context.Response.Headers.CacheControl = "no-cache";
    },
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/healthz", () => Results.Ok(new { ok = true }));
app.MapPortalApi();
app.MapHub<ChatHub>("/hubs/chat");
app.MapHub<BridgeHub>(BridgeHubRoutes.Path);
// SPA: qualquer rota que não seja API/hub cai no index.html (React Router cuida).
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;
