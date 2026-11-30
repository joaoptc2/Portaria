using Microsoft.Extensions.Options;
using Portaria.Bridge;

// Ponte: roda no servidor local do prédio, ao lado do AcessoFacial. Pode rodar como serviço do
// Windows (sc create) ou do Linux (systemd) — os dois são detectados sozinhos.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "Portaria Bridge");
builder.Services.AddSystemd();

builder.Services.Configure<BridgeSettings>(builder.Configuration.GetSection(BridgeSettings.Section));
builder.Services.Configure<AcessoFacialSettings>(builder.Configuration.GetSection(AcessoFacialSettings.Section));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<LocalStore>();
builder.Services.AddHttpClient(nameof(PortalLink), c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHttpClient<IAcessoFacial, AcessoFacialClient>((sp, c) =>
{
    var o = sp.GetRequiredService<IOptions<AcessoFacialSettings>>().Value;
    c.BaseAddress = new Uri(o.BaseUrl.TrimEnd('/') + "/");
    c.Timeout = TimeSpan.FromSeconds(60);
}).ConfigurePrimaryHttpMessageHandler(sp =>
{
    var o = sp.GetRequiredService<IOptions<AcessoFacialSettings>>().Value;
    var handler = new HttpClientHandler();
    if (o.AllowInvalidCertificate)
        handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
    return handler;
});
builder.Services.AddSingleton<PortalLink>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PortalLink>());
builder.Services.AddHostedService<CommandProcessor>();

var host = builder.Build();

var s = host.Services.GetRequiredService<IOptions<BridgeSettings>>().Value;
var f = host.Services.GetRequiredService<IOptions<AcessoFacialSettings>>().Value;
if (string.IsNullOrWhiteSpace(s.PortalUrl) || string.IsNullOrWhiteSpace(s.ApiKey) || string.IsNullOrWhiteSpace(f.BaseUrl))
{
    Console.Error.WriteLine("Configure Bridge:PortalUrl, Bridge:ApiKey e AcessoFacial:BaseUrl (appsettings.json ou variáveis de ambiente).");
    return 1;
}

host.Run();
return 0;
