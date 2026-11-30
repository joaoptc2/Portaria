using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Portaria.Bridge;
using Portaria.Portal.Contracts;
using Portaria.Shared;
using static Portaria.Tests.FlowTests;

namespace Portaria.Tests;

/// <summary>Cadastro por CPF, regras de entrada/saída e gestão das catracas.</summary>
public class RulesTests
{
    private static readonly Guid In = Scenario.EntryReader;
    private static readonly Guid Out = Scenario.ExitReader;

    // ------------------------------------------------------------------ cadastro por CPF

    [Fact]
    public async Task Pessoa_que_volta_e_encontrada_pelo_cpf_sem_duplicar()
    {
        await using var s = await Scenario.CreateAsync();
        var cpf = Scenario.NewCpf();
        var first = await s.WalkInAsync(s.A.Id, "Joana Retorno", cpf);
        Assert.Contains("***", first.Document); // CPF mascarado no pedido

        // Busca exata pelo CPF (com pontuação também vale): nome e foto para conferir o rosto.
        var formatted = $"{cpf[..3]}.{cpf[3..6]}.{cpf[6..9]}-{cpf[9..]}";
        var found = await s.Portaria.GetFromJsonAsync<PersonLookupDto>($"/api/people/by-cpf/{formatted}", Scenario.Json);
        Assert.Equal("Joana Retorno", found!.Name);
        Assert.StartsWith("data:image/jpeg;base64,", found.PhotoDataUrl);

        // Consultório também busca.
        Assert.Equal(HttpStatusCode.OK, (await s.OfficeB.GetAsync($"/api/people/by-cpf/{cpf}")).StatusCode);

        // Segunda visita: sem foto nova e com outro nome digitado → usa o cadastro.
        var second = await s.WalkInAsync(s.B.Id, "Outro Nome Qualquer", cpf, withPhoto: false);
        Assert.Equal("Joana Retorno", second.VisitorName);
        Assert.True(second.HasPhoto);
        Assert.Equal(1, await s.Factory.WithDbAsync(db => db.People.CountAsync()));

        // CPF inválido e CPF sem cadastro.
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Portaria.GetAsync("/api/people/by-cpf/12345678900")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Portaria.GetAsync($"/api/people/by-cpf/{Scenario.NewCpf()}")).StatusCode);
    }

    [Fact]
    public async Task Pessoa_nova_sem_foto_nao_pode_entrar_pela_portaria()
    {
        await using var s = await Scenario.CreateAsync();
        var r = await s.Portaria.PostAsync("/api/requests", Scenario.Form(new()
        {
            ["officeId"] = s.A.Id.ToString(), ["cpf"] = Scenario.NewCpf(), ["visitorName"] = "Sem Foto Nova",
        }, null));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var body = await r.Content.ReadAsStringAsync();
        if (!body.Contains("foto")) Assert.Fail(body);
    }

    [Fact]
    public async Task Foto_sem_aviso_ao_titular_e_recusada()
    {
        await using var s = await Scenario.CreateAsync();
        var r = await s.Portaria.PostAsync("/api/requests", Scenario.Form(new()
        {
            ["officeId"] = s.A.Id.ToString(), ["cpf"] = Scenario.NewCpf(), ["visitorName"] = "Sem Aviso", ["consent"] = "false",
        }, Scenario.FakeJpeg()));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task So_a_administracao_lista_e_consulta_o_cadastro()
    {
        await using var s = await Scenario.CreateAsync();
        var cpf = Scenario.NewCpf();
        await s.WalkInAsync(s.A.Id, "Paulo Historico", cpf);

        Assert.Equal(HttpStatusCode.Forbidden, (await s.Portaria.GetAsync("/api/admin/people")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.OfficeA.GetAsync("/api/admin/people")).StatusCode);

        var page = await s.Admin.GetFromJsonAsync<PeoplePage>("/api/admin/people?q=historico", Scenario.Json);
        var row = Assert.Single(page!.Items);
        Assert.Equal(1, page.Total);
        var byCpf = await s.Admin.GetFromJsonAsync<PeoplePage>($"/api/admin/people?q={cpf[..6]}", Scenario.Json);
        Assert.Single(byCpf!.Items);

        var detail = await s.Admin.GetFromJsonAsync<PersonDetailDto>($"/api/admin/people/{row.Id}", Scenario.Json);
        Assert.Single(detail!.Visits);
        Assert.Equal(HttpStatusCode.OK, (await s.Admin.GetAsync($"/api/admin/people/{row.Id}/photo")).StatusCode);
    }

    [Fact]
    public async Task Apagar_cadastro_anonimiza_o_historico()
    {
        await using var s = await Scenario.CreateAsync();
        var req = await s.WalkInAsync(s.A.Id, "Ana Apagar");
        var personId = (await s.Admin.GetFromJsonAsync<PeoplePage>("/api/admin/people?q=apagar", Scenario.Json))!.Items[0].Id;

        // Pedido em aberto: não deixa apagar.
        Assert.Equal(HttpStatusCode.Conflict, (await s.Admin.DeleteAsync($"/api/admin/people/{personId}")).StatusCode);

        (await s.OfficeA.PostAsJsonAsync($"/api/requests/{req.Id}/deny", new { })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await s.Admin.DeleteAsync($"/api/admin/people/{personId}")).StatusCode);

        var after = await s.GetRequestAsync(s.Portaria, req.Id);
        Assert.Equal("(cadastro apagado)", after.VisitorName);
        var page = await s.Portaria.GetFromJsonAsync<MessagesPage>($"/api/offices/{s.A.Id}/messages", Scenario.Json);
        Assert.DoesNotContain(page!.Messages, m => m.Body.Contains("Ana Apagar"));
    }

    // ------------------------------------------------------------------ regra 1

    [Fact]
    public async Task Regra1_uma_entrada_e_uma_saida_depois_cancela()
    {
        await using var s = await Scenario.CreateAsync();
        await using var bridge = await BridgeHarness.StartAsync(s.Factory, entriesPollSeconds: 0);
        var req = await s.WalkInAsync(s.A.Id, "Regra Um");
        Assert.Equal("SingleUse", req.Rule);
        (await s.OfficeA.PostAsJsonAsync($"/api/requests/{req.Id}/approve", new { })).EnsureSuccessStatusCode();
        await Until(() => bridge.Store.Active().Any());
        await bridge.Processor.RunOnceAsync(CancellationToken.None); // cadastra
        var remote = Assert.Single(bridge.Facial.Visitors).Key;
        Assert.Equal([In, Out], bridge.Facial.CurrentControllers[remote]);
        await bridge.Processor.RunOnceAsync(CancellationToken.None); // confirmado

        // Entrou: sai das leitoras de entrada, fica só na saída.
        bridge.Facial.Entries[remote] = [new RemoteEntry(DateTime.UtcNow, In, "Entrada 1")];
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        Assert.Equal([Out], bridge.Facial.CurrentControllers[remote]);
        await Until(async () => (await s.GetRequestAsync(s.OfficeA, req.Id)).EnteredAtUtc is not null);

        // Uma segunda passagem na entrada não conta de novo.
        bridge.Facial.Entries[remote] = [new RemoteEntry(DateTime.UtcNow.AddSeconds(5), In, "Entrada 1"), .. bridge.Facial.Entries[remote]];
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        Assert.Empty(bridge.Facial.Revoked);

        // Saiu: face removida de tudo.
        bridge.Facial.Entries[remote] = [new RemoteEntry(DateTime.UtcNow.AddSeconds(10), Out, "Saída 1"), .. bridge.Facial.Entries[remote]];
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        Assert.Contains(remote, bridge.Facial.Revoked);
        await Until(async () => (await s.GetRequestAsync(s.OfficeA, req.Id)).ExitedAtUtc is not null);

        var events = await s.Factory.WithDbAsync(db => db.AccessEvents.OrderBy(e => e.OccurredAtUtc).ToListAsync());
        Assert.Equal(2, events.Count);
        Assert.Equal("Entrada 1", events[0].TurnstileName);
        Assert.Equal("Saída 1", events[1].TurnstileName);
        Assert.Empty(bridge.Store.Active());
    }

    // ------------------------------------------------------------------ regra 2

    [Fact]
    public async Task Regra2_saida_so_depois_que_o_consultorio_libera()
    {
        await using var s = await Scenario.CreateAsync();
        (await s.Admin.PutAsJsonAsync($"/api/admin/offices/{s.B.Id}",
            new { name = s.B.Name, floor = s.B.Floor, room = s.B.Room, active = true, rule = "ExitRelease" })).EnsureSuccessStatusCode();
        await using var bridge = await BridgeHarness.StartAsync(s.Factory, entriesPollSeconds: 0);

        var req = await s.WalkInAsync(s.B.Id, "Regra Dois");
        Assert.Equal("ExitRelease", req.Rule);
        // Liberar saída antes de aprovar a entrada não faz sentido.
        Assert.Equal(HttpStatusCode.Conflict, (await s.OfficeB.PostAsync($"/api/requests/{req.Id}/release-exit", null)).StatusCode);

        (await s.OfficeB.PostAsJsonAsync($"/api/requests/{req.Id}/approve", new { })).EnsureSuccessStatusCode();
        await Until(() => bridge.Store.Active().Any());
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        var remote = Assert.Single(bridge.Facial.Visitors).Key;
        Assert.Equal([In], bridge.Facial.CurrentControllers[remote]); // só entrada
        await bridge.Processor.RunOnceAsync(CancellationToken.None);

        // Entrou: fica sem leitora nenhuma até o consultório liberar.
        bridge.Facial.Entries[remote] = [new RemoteEntry(DateTime.UtcNow, In, "Entrada 1")];
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        Assert.Empty(bridge.Facial.CurrentControllers[remote]);
        await Until(async () => (await s.GetRequestAsync(s.OfficeB, req.Id)).EnteredAtUtc is not null);

        // Dentro do prédio: cancelar é bloqueado (prenderia na catraca); portaria não libera saída.
        Assert.Equal(HttpStatusCode.Conflict, (await s.OfficeB.PostAsync($"/api/requests/{req.Id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Portaria.PostAsync($"/api/requests/{req.Id}/release-exit", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.OfficeA.PostAsync($"/api/requests/{req.Id}/release-exit", null)).StatusCode);

        var inside = await s.OfficeB.GetFromJsonAsync<List<AccessRequestDto>>("/api/requests?scope=inside", Scenario.Json);
        Assert.Single(inside!);

        var released = await s.OfficeB.PostAsync($"/api/requests/{req.Id}/release-exit", null);
        Assert.True(released.IsSuccessStatusCode, await released.Content.ReadAsStringAsync());
        await Until(() => bridge.Store.Active().Any(c => c.Command.Type == BridgeCommandType.AllowExit));
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        Assert.Equal([Out], bridge.Facial.CurrentControllers[remote]);

        bridge.Facial.Entries[remote] = [new RemoteEntry(DateTime.UtcNow.AddSeconds(10), Out, "Saída 1"), .. bridge.Facial.Entries[remote]];
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        Assert.Contains(remote, bridge.Facial.Revoked);
        await Until(async () => (await s.GetRequestAsync(s.OfficeB, req.Id)).ExitedAtUtc is not null);
    }

    [Fact]
    public async Task Regra1_nao_tem_liberacao_de_saida()
    {
        await using var s = await Scenario.CreateAsync();
        var req = await s.WalkInAsync(s.A.Id);
        (await s.OfficeA.PostAsJsonAsync($"/api/requests/{req.Id}/approve", new { })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await s.OfficeA.PostAsync($"/api/requests/{req.Id}/release-exit", null)).StatusCode);
    }

    [Fact]
    public void Leitoras_desejadas_seguem_a_regra()
    {
        StoredCommand Item(AccessRule rule, bool entered = false, bool exitAllowed = false, bool exited = false) => new()
        {
            Command = new BridgeCommand(Guid.NewGuid(), BridgeCommandType.RegisterVisitor, Guid.NewGuid(), "X", null,
                DateTime.UtcNow, DateTime.UtcNow.AddHours(1), true, null, rule, [In], [Out]),
            EnteredAtUtc = entered ? DateTime.UtcNow : null,
            ExitAllowed = exitAllowed,
            ExitedAtUtc = exited ? DateTime.UtcNow : null,
        };
        Assert.Equal([In, Out], CommandProcessor.DesiredControllers(Item(AccessRule.SingleUse)));
        Assert.Equal([Out], CommandProcessor.DesiredControllers(Item(AccessRule.SingleUse, entered: true)));
        Assert.Equal([In], CommandProcessor.DesiredControllers(Item(AccessRule.ExitRelease)));
        Assert.Empty(CommandProcessor.DesiredControllers(Item(AccessRule.ExitRelease, entered: true)));
        Assert.Equal([Out], CommandProcessor.DesiredControllers(Item(AccessRule.ExitRelease, entered: true, exitAllowed: true)));
        Assert.Empty(CommandProcessor.DesiredControllers(Item(AccessRule.SingleUse, entered: true, exited: true)));
    }

    // ------------------------------------------------------------------ catracas

    [Fact]
    public async Task Admin_cadastra_edita_e_testa_leitoras_pela_ponte()
    {
        await using var s = await Scenario.CreateAsync();

        // Sem Ponte: a tela mostra o aviso e cadastrar falha com mensagem clara.
        var offline = await s.Admin.GetFromJsonAsync<TurnstilesPage>("/api/admin/turnstiles", Scenario.Json);
        Assert.False(offline!.BridgeOnline);
        Assert.Equal(2, offline.Items.Count);
        var fail = await s.Admin.PostAsJsonAsync("/api/admin/turnstiles",
            new { name = "Entrada 2", ipAddress = "192.168.0.52", port = 8000, serialNumber = "ABCDEF0123456789", direction = "Entry" });
        Assert.Equal(HttpStatusCode.BadGateway, fail.StatusCode);
        Assert.Contains("desconectado", await fail.Content.ReadAsStringAsync());

        await using var bridge = await BridgeHarness.StartAsync(s.Factory);
        var created = await s.Admin.PostAsJsonAsync("/api/admin/turnstiles",
            new { name = "Entrada 2", ipAddress = "192.168.0.52", port = 8000, serialNumber = "ABCDEF0123456789", direction = "Entry" });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var id = (await created.Content.ReadFromJsonAsync<Dictionary<string, Guid>>(Scenario.Json))!["id"];
        Assert.True(bridge.Facial.Readers.ContainsKey(id));

        // Validação: número de série com tamanho errado.
        var bad = await s.Admin.PostAsJsonAsync("/api/admin/turnstiles",
            new { name = "X", ipAddress = "192.168.0.53", port = 8000, serialNumber = "123", direction = "Exit" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var edited = await s.Admin.PutAsJsonAsync($"/api/admin/turnstiles/{id}",
            new { name = "Entrada 2 (nova)", ipAddress = "192.168.0.60", port = 8000, serialNumber = "ABCDEF0123456789", direction = "Exit", active = true });
        Assert.True(edited.IsSuccessStatusCode, await edited.Content.ReadAsStringAsync());
        Assert.Equal("192.168.0.60", bridge.Facial.Readers[id].IpAddress);

        var page = await s.Admin.GetFromJsonAsync<TurnstilesPage>("/api/admin/turnstiles", Scenario.Json);
        Assert.True(page!.BridgeOnline);
        var row = page.Items.Single(t => t.Id == id);
        Assert.Equal("Exit", row.Direction);
        Assert.True(row.Online);

        Assert.Equal(HttpStatusCode.OK, (await s.Admin.PostAsync($"/api/admin/turnstiles/{id}/test", null)).StatusCode);

        // Leitora que já existia no AcessoFacial aparece como "não vinculada" e pode ser vinculada.
        var orphan = Guid.NewGuid();
        bridge.Facial.Readers[orphan] = new RemoteTurnstile(orphan, "Antiga", "192.168.0.70", 8000, "0000000000000070", true, null, null);
        page = await s.Admin.GetFromJsonAsync<TurnstilesPage>("/api/admin/turnstiles", Scenario.Json);
        Assert.Contains(page!.Unlinked, u => u.Id == orphan);
        (await s.Admin.PostAsJsonAsync("/api/admin/turnstiles/link", new { id = orphan, name = "Antiga", direction = "Entry" })).EnsureSuccessStatusCode();

        // Excluir também no AcessoFacial.
        Assert.Equal(HttpStatusCode.NoContent, (await s.Admin.DeleteAsync($"/api/admin/turnstiles/{id}?remover=true")).StatusCode);
        Assert.False(bridge.Facial.Readers.ContainsKey(id));

        // Portaria não mexe em catracas.
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Portaria.GetAsync("/api/admin/turnstiles")).StatusCode);
    }

    [Fact]
    public async Task Sem_leitora_de_entrada_o_pedido_falha_com_aviso()
    {
        await using var s = await Scenario.CreateAsync();
        await s.Factory.WithDbAsync(async db => await db.Turnstiles.ExecuteDeleteAsync());
        await using var bridge = await BridgeHarness.StartAsync(s.Factory);
        var req = await s.WalkInAsync(s.A.Id);
        (await s.OfficeA.PostAsJsonAsync($"/api/requests/{req.Id}/approve", new { })).EnsureSuccessStatusCode();
        await Until(() => bridge.Store.Active().Any());
        await bridge.Processor.RunOnceAsync(CancellationToken.None);
        await Until(async () => (await s.GetRequestAsync(s.Portaria, req.Id)).AccessStatus == "Failed");
        Assert.Contains("ENTRADA", (await s.GetRequestAsync(s.Portaria, req.Id)).AccessMessage);
    }

    [Fact]
    public async Task Teste_de_notificacao_sem_aparelho_explica_o_que_fazer()
    {
        await using var s = await Scenario.CreateAsync();
        var r = await s.OfficeA.PostAsync("/api/push/test", null);
        r.EnsureSuccessStatusCode();
        var body = await r.Content.ReadAsStringAsync();
        Assert.Contains("Ativar alertas", body);
    }
}
