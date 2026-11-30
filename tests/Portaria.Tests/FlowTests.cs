using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Portaria.Bridge;
using Portaria.Portal.Contracts;
using Portaria.Portal.Domain;
using Portaria.Shared;

namespace Portaria.Tests;

public class FlowTests
{
    private static readonly Guid EntryReader = Scenario.EntryReader;
    private static readonly Guid ExitReader = Scenario.ExitReader;

    // ------------------------------------------------------------------ regras do Portal

    [Fact]
    public async Task Portaria_pede_e_so_o_consultorio_dono_decide()
    {
        await using var s = await Scenario.CreateAsync();
        var req = await s.WalkInAsync(s.A.Id);
        Assert.Equal("Pending", req.Status);
        Assert.True(req.HasPhoto);

        // Outro consultório não vê nem decide.
        Assert.Equal(HttpStatusCode.Forbidden, (await s.OfficeB.GetAsync($"/api/requests/{req.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.OfficeB.PostAsJsonAsync($"/api/requests/{req.Id}/approve", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.OfficeB.GetAsync($"/api/offices/{s.A.Id}/messages")).StatusCode);
        // A portaria pede, mas não libera.
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Portaria.PostAsJsonAsync($"/api/requests/{req.Id}/approve", new { })).StatusCode);

        var ok = await s.OfficeA.PostAsJsonAsync($"/api/requests/{req.Id}/approve", new { note = "Pode subir, sala 501" });
        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
        var approved = (await ok.Content.ReadFromJsonAsync<AccessRequestDto>(Scenario.Json))!;
        Assert.Equal("Approved", approved.Status);
        Assert.Equal("Queued", approved.AccessStatus);

        // Clique duplo / segunda pessoa: conflito com mensagem clara.
        var again = await s.OfficeA.PostAsJsonAsync($"/api/requests/{req.Id}/deny", new { });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var outbox = await s.Factory.WithDbAsync(db => db.Outbox.Where(o => o.AccessRequestId == req.Id).ToListAsync());
        Assert.Single(outbox);
        Assert.Equal(BridgeCommandType.RegisterVisitor, outbox[0].Type);

        // A conversa tem o cartão e a decisão.
        var page = await s.Portaria.GetFromJsonAsync<MessagesPage>($"/api/offices/{s.A.Id}/messages", Scenario.Json);
        Assert.Contains(page!.Messages, m => m.Kind == "AccessRequest");
        Assert.Contains(page.Messages, m => m.Body.Contains("liberou"));
        Assert.Contains(page.Requests, r => r.Id == req.Id);
    }

    [Fact]
    public async Task Recusa_mantem_o_cadastro_da_pessoa()
    {
        await using var s = await Scenario.CreateAsync();
        var req = await s.WalkInAsync(s.A.Id);
        (await s.OfficeA.PostAsJsonAsync($"/api/requests/{req.Id}/deny", new { note = "Não temos horário" })).EnsureSuccessStatusCode();
        var after = await s.GetRequestAsync(s.Portaria, req.Id);
        Assert.Equal("Denied", after.Status);
        // O cadastro (nome, CPF, foto) fica guardado para a próxima visita.
        Assert.True(after.HasPhoto);
        Assert.Equal(HttpStatusCode.OK, (await s.Portaria.GetAsync($"/api/requests/{req.Id}/photo")).StatusCode);
    }

    [Fact]
    public async Task Foto_que_nao_e_imagem_e_recusada()
    {
        await using var s = await Scenario.CreateAsync();
        var r = await s.Portaria.PostAsync("/api/requests",
            Scenario.Form(new() { ["officeId"] = s.A.Id.ToString(), ["cpf"] = Scenario.NewCpf(), ["visitorName"] = "Fulano Teste", ["consent"] = "true" }, new byte[5000]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Formato", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Chat_conta_nao_lidas_e_isola_consultorios()
    {
        await using var s = await Scenario.CreateAsync();
        (await s.Portaria.PostAsJsonAsync($"/api/offices/{s.A.Id}/messages", new { body = "Chegou uma entrega" })).EnsureSuccessStatusCode();

        var convA = await s.OfficeA.GetFromJsonAsync<List<ConversationDto>>("/api/conversations", Scenario.Json);
        Assert.Single(convA!);
        Assert.Equal(1, convA![0].Unread);

        var convB = await s.OfficeB.GetFromJsonAsync<List<ConversationDto>>("/api/conversations", Scenario.Json);
        Assert.Single(convB!);
        Assert.Equal(s.B.Id, convB![0].OfficeId);
        Assert.Equal(0, convB[0].Unread);

        (await s.OfficeA.PostAsync($"/api/offices/{s.A.Id}/read", null)).EnsureSuccessStatusCode();
        convA = await s.OfficeA.GetFromJsonAsync<List<ConversationDto>>("/api/conversations", Scenario.Json);
        Assert.Equal(0, convA![0].Unread);

        var convP = await s.Portaria.GetFromJsonAsync<List<ConversationDto>>("/api/conversations", Scenario.Json);
        Assert.Equal(2, convP!.Count);
    }

    [Fact]
    public async Task Pre_cadastro_sem_foto_gera_link_de_selfie_de_uso_unico()
    {
        await using var s = await Scenario.CreateAsync();
        var from = DateTime.UtcNow.AddDays(1);
        var r = await s.OfficeA.PostAsync("/api/preregistrations", Scenario.Form(new()
        {
            ["cpf"] = Scenario.NewCpf(),
            ["consent"] = "true",
            ["visitorName"] = "Maria Paciente",
            ["phone"] = "31999999999",
            ["validFrom"] = from.ToString("O"),
            ["validUntil"] = from.AddHours(3).ToString("O"),
        }, null));
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        var pre = (await r.Content.ReadFromJsonAsync<AccessRequestDto>(Scenario.Json))!;
        Assert.Equal("AwaitingPhoto", pre.Status);
        Assert.NotNull(pre.SelfiePath);
        var token = pre.SelfiePath!.Split('/').Last();

        var anon = s.Factory.CreateClient();
        var info = await anon.GetFromJsonAsync<SelfieInfoDto>($"/api/selfie/{token}", Scenario.Json);
        Assert.Equal("Maria Paciente", info!.VisitorName);

        // Sem consentimento não aceita.
        var noConsent = await anon.PostAsync($"/api/selfie/{token}", Scenario.Form(new() { ["consent"] = "false" }, Scenario.FakeJpeg()));
        Assert.Equal(HttpStatusCode.BadRequest, noConsent.StatusCode);

        var sent = await anon.PostAsync($"/api/selfie/{token}", Scenario.Form(new() { ["consent"] = "true" }, Scenario.FakeJpeg()));
        Assert.Equal(HttpStatusCode.NoContent, sent.StatusCode);

        var after = await s.GetRequestAsync(s.OfficeA, pre.Id);
        Assert.Equal("Approved", after.Status);
        Assert.Equal("Queued", after.AccessStatus);
        Assert.Null(after.SelfiePath);

        // Link já usado.
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"/api/selfie/{token}")).StatusCode);
    }

    [Fact]
    public async Task Pre_cadastro_valida_janela()
    {
        await using var s = await Scenario.CreateAsync();
        var from = DateTime.UtcNow.AddHours(5);
        var r = await s.OfficeA.PostAsync("/api/preregistrations", Scenario.Form(new()
        {
            ["cpf"] = Scenario.NewCpf(),
            ["consent"] = "true",
            ["visitorName"] = "Maria Paciente",
            ["validFrom"] = from.ToString("O"),
            ["validUntil"] = from.AddHours(-1).ToString("O"),
        }, Scenario.FakeJpeg()));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);

        // Portaria não faz pré-cadastro.
        var p = await s.Portaria.PostAsync("/api/preregistrations", Scenario.Form(new()
        {
            ["cpf"] = Scenario.NewCpf(),
            ["consent"] = "true",
            ["visitorName"] = "Maria Paciente",
            ["validFrom"] = from.ToString("O"),
            ["validUntil"] = from.AddHours(1).ToString("O"),
        }, Scenario.FakeJpeg()));
        Assert.Equal(HttpStatusCode.Forbidden, p.StatusCode);
    }

    [Fact]
    public async Task Pedido_sem_resposta_expira()
    {
        await using var s = await Scenario.CreateAsync();
        var req = await s.WalkInAsync(s.A.Id);
        await s.Factory.WithDbAsync(async db =>
        {
            var r = await db.AccessRequests.FindAsync(req.Id);
            r!.CreatedAtUtc = DateTime.UtcNow.AddHours(-1);
            return await db.SaveChangesAsync();
        });
        await s.Factory.WithDbAsync(async db =>
        {
            using var scope = s.Factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<Portaria.Portal.Services.AccessRequestService>()
                .RunHousekeepingAsync(CancellationToken.None);
        });
        var after = await s.GetRequestAsync(s.Portaria, req.Id);
        Assert.Equal("Expired", after.Status);
    }

    [Fact]
    public async Task Usuario_desativado_perde_a_sessao()
    {
        await using var s = await Scenario.CreateAsync();
        var users = await s.Admin.GetFromJsonAsync<List<UserDto>>("/api/admin/users", Scenario.Json);
        var ana = users!.Single(u => u.Username == "sorriso");
        (await s.Admin.PutAsJsonAsync($"/api/admin/users/{ana.Id}",
            new { username = "sorriso", displayName = ana.DisplayName, role = "Consultorio", officeId = s.A.Id, active = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.OfficeA.GetAsync("/api/conversations")).StatusCode);
    }

    // ------------------------------------------------------------------ Portal + Ponte de ponta a ponta

    [Fact]
    public async Task Fluxo_completo_portaria_libera_ponte_cadastra_e_avisa_entrada()
    {
        await using var s = await Scenario.CreateAsync();
        await using var bridge = await BridgeHarness.StartAsync(s.Factory);

        var req = await s.WalkInAsync(s.A.Id, "Carlos Visitante");
        (await s.OfficeA.PostAsJsonAsync($"/api/requests/{req.Id}/approve", new { })).EnsureSuccessStatusCode();

        // A Ponte recebe o comando (com a foto) e confirma.
        await Until(() => bridge.Store.Active().Any(c => c.Command.AccessRequestId == req.Id));
        var stored = bridge.Store.Active().Single(c => c.Command.AccessRequestId == req.Id);
        Assert.NotNull(stored.Photo);
        await Until(async () => await s.Factory.WithDbAsync(db => db.Outbox.AllAsync(o => o.AckedAtUtc != null)));

        // Cadastra no AcessoFacial e acompanha até "synced".
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        var remote = Assert.Single(bridge.Facial.Visitors);
        Assert.Equal("Carlos Visitante", remote.Value.Name);
        Assert.Equal([EntryReader, ExitReader], remote.Value.Controllers); // regra 1: entrada + saída
        await bridge.Processor.RunOnceAsync(CancellationToken.None);

        await Until(async () => (await s.GetRequestAsync(s.Portaria, req.Id)).AccessStatus == "Registered");
        var registered = await s.GetRequestAsync(s.Portaria, req.Id);
        Assert.True(registered.HasPhoto); // fica no cadastro da pessoa para a próxima visita
        Assert.Null(bridge.Store.Active().Single(c => c.Command.AccessRequestId == req.Id).Photo);

        // Passou na catraca.
        bridge.Facial.Entries[remote.Key] = [new RemoteEntry(DateTime.UtcNow, EntryReader, "Catraca 1")];
        bridge.ForceEntriesCheck();
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        await Until(async () => (await s.GetRequestAsync(s.OfficeA, req.Id)).EnteredAtUtc is not null);

        var page = await s.OfficeA.GetFromJsonAsync<MessagesPage>($"/api/offices/{s.A.Id}/messages", Scenario.Json);
        Assert.Contains(page!.Messages, m => m.Body.Contains("Pode subir"));
        Assert.Contains(page.Messages, m => m.Body.Contains("entrou às") && m.Body.Contains("Entrada 1"));
    }

    [Fact]
    public async Task Foto_sem_rosto_volta_como_falha_explicada()
    {
        await using var s = await Scenario.CreateAsync();
        await using var bridge = await BridgeHarness.StartAsync(s.Factory);
        bridge.Facial.NextOverall = "failed";
        bridge.Facial.NextError = "Foto sem rosto detectável (código 3).";

        var req = await s.WalkInAsync(s.A.Id);
        (await s.OfficeA.PostAsJsonAsync($"/api/requests/{req.Id}/approve", new { })).EnsureSuccessStatusCode();
        await Until(() => bridge.Store.Active().Any());
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        await bridge.Processor.RunOnceAsync(CancellationToken.None);

        await Until(async () => (await s.GetRequestAsync(s.Portaria, req.Id)).AccessStatus == "Failed");
        var failed = await s.GetRequestAsync(s.Portaria, req.Id);
        Assert.Contains("rosto", failed.AccessMessage);
    }

    [Fact]
    public async Task Pre_cadastro_futuro_fica_agendado_ate_a_antecedencia()
    {
        await using var s = await Scenario.CreateAsync();
        await using var bridge = await BridgeHarness.StartAsync(s.Factory);

        var from = DateTime.UtcNow.AddDays(2);
        var r = await s.OfficeA.PostAsync("/api/preregistrations", Scenario.Form(new()
        {
            ["cpf"] = Scenario.NewCpf(),
            ["consent"] = "true",
            ["visitorName"] = "Paciente Futuro",
            ["validFrom"] = from.ToString("O"),
            ["validUntil"] = from.AddHours(2).ToString("O"),
        }, Scenario.FakeJpeg()));
        r.EnsureSuccessStatusCode();
        var pre = (await r.Content.ReadFromJsonAsync<AccessRequestDto>(Scenario.Json))!;

        await Until(() => bridge.Store.Active().Any(c => c.Command.AccessRequestId == pre.Id));
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        Assert.Empty(bridge.Facial.Visitors); // ainda não é hora
        await Until(async () => (await s.GetRequestAsync(s.OfficeA, pre.Id)).AccessStatus == "Scheduled");

        // Cancelado antes da hora: só descarta, nada vai para as catracas.
        (await s.OfficeA.PostAsync($"/api/requests/{pre.Id}/cancel", null)).EnsureSuccessStatusCode();
        await Until(() => bridge.Store.Active().Any(c => c.Command.Type == BridgeCommandType.RevokeVisitor));
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        Assert.Empty(bridge.Facial.Visitors);
        Assert.Empty(bridge.Store.Active());
    }

    [Fact]
    public async Task Cancelar_depois_de_cadastrado_remove_da_catraca()
    {
        await using var s = await Scenario.CreateAsync();
        await using var bridge = await BridgeHarness.StartAsync(s.Factory);
        var req = await s.WalkInAsync(s.A.Id);
        (await s.OfficeA.PostAsJsonAsync($"/api/requests/{req.Id}/approve", new { })).EnsureSuccessStatusCode();
        await Until(() => bridge.Store.Active().Any());
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        await Until(async () => (await s.GetRequestAsync(s.Portaria, req.Id)).AccessStatus == "Registered");

        (await s.Portaria.PostAsync($"/api/requests/{req.Id}/cancel", null)).EnsureSuccessStatusCode();
        await Until(() => bridge.Store.Active().Any(c => c.Command.Type == BridgeCommandType.RevokeVisitor));
        await bridge.Processor.RunOnceAsync(CancellationToken.None);

        Assert.Single(bridge.Facial.Revoked);
        await Until(async () => (await s.GetRequestAsync(s.Portaria, req.Id)).AccessStatus == "Revoked");
    }

    [Fact]
    public async Task Servidor_facial_fora_do_ar_tenta_de_novo_sem_perder_o_pedido()
    {
        await using var s = await Scenario.CreateAsync();
        await using var bridge = await BridgeHarness.StartAsync(s.Factory);
        bridge.Facial.Down = true;
        var req = await s.WalkInAsync(s.A.Id);
        (await s.OfficeA.PostAsJsonAsync($"/api/requests/{req.Id}/approve", new { })).EnsureSuccessStatusCode();
        await Until(() => bridge.Store.Active().Any());

        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        var item = bridge.Store.Active().Single();
        Assert.Equal(CommandState.Waiting, item.State);
        Assert.Equal(1, item.Attempts);
        Assert.NotNull(item.Photo);

        bridge.Facial.Down = false;
        bridge.Clock.Advance(TimeSpan.FromMinutes(2));
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        Assert.Single(bridge.Facial.Visitors);
    }

    [Fact]
    public async Task Ponte_com_chave_errada_e_recusada()
    {
        await using var s = await Scenario.CreateAsync();
        await using var bridge = await BridgeHarness.StartAsync(s.Factory, apiKey: "errada", waitConnected: false);
        await Task.Delay(1500);
        var status = await s.Portaria.GetFromJsonAsync<BridgeStatusDto>("/api/bridge/status", Scenario.Json);
        Assert.False(status!.Connected);
        var photo = await s.Factory.CreateClient().GetAsync($"/api/bridge/requests/{Guid.NewGuid()}/photo");
        Assert.Equal(HttpStatusCode.Unauthorized, photo.StatusCode);
    }

    [Theory]
    [InlineData("Foto sem rosto detectável (código 3).", "não encontrou um rosto")]
    [InlineData("Face duplicada: já cadastrada como #12", "já está cadastrado")]
    [InlineData("outro erro", "outro erro")]
    public void Erros_do_aparelho_viram_texto_para_a_recepcao(string raw, string expected) =>
        Assert.Contains(expected, CommandProcessor.Friendly(raw));

    // ------------------------------------------------------------------ auxiliares

    internal static async Task Until(Func<bool> condition, int timeoutMs = 10000)
    {
        var start = Environment.TickCount64;
        while (!condition())
        {
            if (Environment.TickCount64 - start > timeoutMs) Assert.Fail("Condição não atingida a tempo.");
            await Task.Delay(50);
        }
    }

    internal static async Task Until(Func<Task<bool>> condition, int timeoutMs = 10000)
    {
        var start = Environment.TickCount64;
        while (!await condition())
        {
            if (Environment.TickCount64 - start > timeoutMs) Assert.Fail("Condição não atingida a tempo.");
            await Task.Delay(50);
        }
    }

    /// <summary>Ponte real (PortalLink + CommandProcessor) ligada ao Portal em memória.</summary>
    internal sealed class BridgeHarness : IAsyncDisposable
    {
        public required LocalStore Store { get; init; }
        public required FakeAcessoFacial Facial { get; init; }
        public required CommandProcessor Processor { get; init; }
        public required PortalLink Link { get; init; }
        public required ManualClock Clock { get; init; }
        private string _dbPath = "";

        public static async Task<BridgeHarness> StartAsync(PortalFactory factory, string apiKey = PortalFactory.BridgeKey, bool waitConnected = true, int entriesPollSeconds = 3600)
        {
            var path = Path.Combine(Path.GetTempPath(), $"bridge-test-{Guid.NewGuid():N}.db");
            var store = new LocalStore($"Data Source={path};Pooling=False");
            var settings = Options.Create(new BridgeSettings { PortalUrl = factory.Server.BaseAddress.ToString(), ApiKey = apiKey, EntriesPollSeconds = entriesPollSeconds });
            var facial = new FakeAcessoFacial();
            var link = new PortalLink(settings, store, new TestHttpFactory(factory), facial, NullLogger<PortalLink>.Instance,
                () => factory.Server.CreateHandler());
            var clock = new ManualClock();
            var processor = new CommandProcessor(store, facial, link, settings, clock, NullLogger<CommandProcessor>.Instance);
            await link.StartAsync(CancellationToken.None);
            if (waitConnected) await Until(() => link.Connected);
            if (waitConnected)
            {
                var tracker = factory.Services.GetRequiredService<Portaria.Portal.Realtime.BridgeConnectionTracker>();
                await Until(() => tracker.Connected);
            }
            return new BridgeHarness { Store = store, Facial = facial, Processor = processor, Link = link, Clock = clock, _dbPath = path };
        }

        public void ForceEntriesCheck() => Clock.Advance(TimeSpan.FromHours(2));

        public async ValueTask DisposeAsync()
        {
            await Link.StopAsync(CancellationToken.None);
            try { File.Delete(_dbPath); } catch { }
        }
    }

    private sealed class TestHttpFactory(PortalFactory factory) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(factory.Server.CreateHandler());
    }

    internal sealed class ManualClock : TimeProvider
    {
        private TimeSpan _offset;
        public void Advance(TimeSpan by) => _offset += by;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + _offset;
    }
}
