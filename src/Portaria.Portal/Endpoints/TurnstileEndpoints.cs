using Microsoft.EntityFrameworkCore;
using Portaria.Portal.Contracts;
using Portaria.Portal.Data;
using Portaria.Portal.Domain;
using Portaria.Portal.Realtime;
using Portaria.Portal.Services;
using Portaria.Shared;

namespace Portaria.Portal.Endpoints;

/// <summary>
/// Gestão das catracas (leitoras faciais) pelo Portal. O cadastro técnico (IP, número de série,
/// senha) é feito no AcessoFacial através da Ponte, na hora; o Portal guarda o sentido de cada
/// leitora (entrada ou saída), que é o que as regras dos consultórios usam.
/// </summary>
public static class TurnstileEndpoints
{
    public static void Map(RouteGroupBuilder g)
    {
        g.MapGet("", async (PortalDbContext db, BridgeRpcClient rpc, CancellationToken ct) =>
        {
            var local = await db.Turnstiles.AsNoTracking().OrderBy(t => t.Direction).ThenBy(t => t.Name).ToListAsync(ct);
            var remote = await rpc.CallAsync<IReadOnlyList<RemoteTurnstile>>(BridgeRpc.ListTurnstiles, null, ct);
            var byId = remote.Ok ? remote.Value!.ToDictionary(r => r.Id) : new Dictionary<Guid, RemoteTurnstile>();

            var items = local.Select(t =>
            {
                byId.TryGetValue(t.Id, out var r);
                return new TurnstileDto(t.Id, t.Name, t.Direction.ToString(), t.Active,
                    r?.IpAddress, r?.Port, r?.SerialNumber, r?.Online, r?.LastSeenUtc,
                    remote.Ok && r is null ? "Não existe mais no AcessoFacial." : r?.LastError);
            }).ToList();
            var linked = local.Select(t => t.Id).ToHashSet();
            var unlinked = remote.Ok ? remote.Value!.Where(r => !linked.Contains(r.Id)).ToList() : [];
            return Results.Ok(new TurnstilesPage(remote.Ok, remote.Error, items, unlinked));
        });

        // Cadastra uma leitora nova no AcessoFacial e já registra o sentido.
        g.MapPost("", async (SaveTurnstileDto req, PortalDbContext db, BridgeRpcClient rpc, CancellationToken ct) =>
        {
            if (Validate(req, isNew: true) is { } err) return err;
            var result = await rpc.CallAsync<RemoteTurnstile>(BridgeRpc.SaveTurnstile,
                new SaveTurnstileRequest(null, req.Name!.Trim(), req.IpAddress!.Trim(), req.Port, req.SerialNumber!.Trim(), req.Password), ct);
            if (!result.Ok) return Results.Problem(result.Error, statusCode: 502);

            db.Turnstiles.Add(new Turnstile
            {
                Id = result.Value!.Id, Name = req.Name!.Trim(), Direction = ParseDirection(req.Direction)!.Value, Active = req.Active,
            });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { id = result.Value.Id });
        });

        g.MapPut("/{id:guid}", async (Guid id, SaveTurnstileDto req, PortalDbContext db, BridgeRpcClient rpc, CancellationToken ct) =>
        {
            var t = await db.Turnstiles.FindAsync([id], ct);
            if (t is null) return Results.NotFound();
            if (Validate(req, isNew: false) is { } err) return err;
            var result = await rpc.CallAsync<RemoteTurnstile>(BridgeRpc.SaveTurnstile,
                new SaveTurnstileRequest(id, req.Name!.Trim(), req.IpAddress!.Trim(), req.Port, req.SerialNumber!.Trim(), req.Password), ct);
            if (!result.Ok) return Results.Problem(result.Error, statusCode: 502);

            t.Name = req.Name!.Trim();
            t.Direction = ParseDirection(req.Direction)!.Value;
            t.Active = req.Active;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // Leitora que já existe no AcessoFacial: só marca o sentido (sem mexer no aparelho).
        g.MapPost("/link", async (LinkTurnstileDto req, PortalDbContext db, CancellationToken ct) =>
        {
            if (ParseDirection(req.Direction) is not { } dir) return Results.Problem("Escolha Entrada ou Saída.", statusCode: 400);
            if (await db.Turnstiles.AnyAsync(t => t.Id == req.Id, ct)) return Results.Problem("Essa leitora já está vinculada.", statusCode: 409);
            var name = AccessRequestService.Clean(req.Name, 120) ?? "Leitora";
            db.Turnstiles.Add(new Turnstile { Id = req.Id, Name = name, Direction = dir });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // Por padrão só desvincula do Portal; com ?remover=true também exclui no AcessoFacial.
        g.MapDelete("/{id:guid}", async (Guid id, bool? remover, PortalDbContext db, BridgeRpcClient rpc, CancellationToken ct) =>
        {
            var t = await db.Turnstiles.FindAsync([id], ct);
            if (t is null) return Results.NotFound();
            if (remover == true)
            {
                var result = await rpc.CallAsync<bool>(BridgeRpc.DeleteTurnstile, id, ct);
                if (!result.Ok) return Results.Problem(result.Error, statusCode: 502);
            }
            db.Turnstiles.Remove(t);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        g.MapPost("/{id:guid}/test", async (Guid id, BridgeRpcClient rpc, CancellationToken ct) =>
        {
            var result = await rpc.CallAsync<string>(BridgeRpc.TestTurnstile, id, ct);
            return result.Ok ? Results.Ok(new { message = result.Value }) : Results.Problem(result.Error, statusCode: 502);
        });
    }

    private static TurnstileDirection? ParseDirection(string? s) =>
        Enum.TryParse<TurnstileDirection>(s, out var d) && Enum.IsDefined(d) ? d : null;

    private static IResult? Validate(SaveTurnstileDto req, bool isNew)
    {
        if (string.IsNullOrWhiteSpace(req.Name)) return Results.Problem("Informe o nome da leitora.", statusCode: 400);
        if (string.IsNullOrWhiteSpace(req.IpAddress) || !System.Net.IPAddress.TryParse(req.IpAddress.Trim(), out _))
            return Results.Problem("IP inválido (ex.: 192.168.0.50).", statusCode: 400);
        if (req.Port is < 1 or > 65535) return Results.Problem("Porta inválida.", statusCode: 400);
        var sn = (req.SerialNumber ?? "").Trim();
        if (sn.Length != 16 || !sn.All(char.IsAsciiLetterOrDigit))
            return Results.Problem("O número de série tem 16 caracteres (etiqueta do aparelho).", statusCode: 400);
        if (ParseDirection(req.Direction) is null) return Results.Problem("Escolha Entrada ou Saída.", statusCode: 400);
        return null;
    }
}
