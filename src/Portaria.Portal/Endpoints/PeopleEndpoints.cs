using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Portaria.Portal.Auth;
using Portaria.Portal.Contracts;
using Portaria.Portal.Data;
using Portaria.Portal.Domain;
using Portaria.Portal.Services;

namespace Portaria.Portal.Endpoints;

/// <summary>
/// Cadastro de pessoas. Portaria e consultório só fazem BUSCA EXATA por CPF (com limite por
/// minuto, para ninguém varrer CPFs); listar, consultar histórico, editar e apagar é só da
/// administração.
/// </summary>
public static class PeopleEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/people/by-cpf/{cpf}", async (string cpf, PortalDbContext db, ILoggerFactory logs, ClaimsPrincipal p) =>
        {
            var digits = Cpf.Normalize(cpf);
            if (digits is null) return Results.Problem("CPF inválido. Confira os 11 números.", statusCode: 400);

            var person = await db.People.AsNoTracking().FirstOrDefaultAsync(x => x.Cpf == digits);
            // Toda busca fica no log (quem buscou e se achou), para auditoria.
            logs.CreateLogger("Portaria.Busca").LogInformation("Busca de CPF {Cpf} por {User} ({Role}): {Result}",
                Cpf.Mask(digits), p.Name(), p.Role(), person is null ? "não encontrado" : "encontrado");
            if (person is null) return Results.NotFound();

            string? photo = null;
            if (person.PhotoUpdatedAtUtc is not null)
            {
                var stored = await db.PersonPhotos.AsNoTracking().FirstOrDefaultAsync(x => x.PersonId == person.Id);
                if (stored is not null) photo = $"data:{stored.ContentType};base64,{Convert.ToBase64String(stored.Bytes)}";
            }
            return Results.Ok(new PersonLookupDto(person.Id, Cpf.Format(person.Cpf), person.Name, person.Phone, photo,
                Mapping.Utc(person.LastVisitAtUtc)));
        }).RequireAuthorization().RequireRateLimiting("cpf");

        var admin = api.MapGroup("/admin/people").RequireAuthorization(Policies.Admin);

        admin.MapGet("", async (string? q, int? page, PortalDbContext db) =>
        {
            const int size = 50;
            var query = db.People.AsNoTracking();
            var term = (q ?? "").Trim();
            if (term.Length > 0)
            {
                var digits = new string(term.Where(char.IsAsciiDigit).ToArray());
                query = digits.Length >= 3 && digits.Length == term.Count(c => !".-/ ".Contains(c))
                    ? query.Where(x => x.Cpf.Contains(digits))
                    : query.Where(x => x.Name.ToLower().Contains(term.ToLower()));
            }
            var total = await query.CountAsync();
            var rows = await query
                .OrderByDescending(x => x.LastVisitAtUtc ?? x.CreatedAtUtc)
                .Skip(Math.Max(0, (page ?? 1) - 1) * size).Take(size)
                .Select(x => new
                {
                    x.Id, x.Cpf, x.Name, x.Phone, x.PhotoUpdatedAtUtc, x.CreatedAtUtc, x.LastVisitAtUtc,
                    Visits = db.AccessEvents.Count(e => e.PersonId == x.Id && e.Direction == TurnstileDirection.Entry),
                })
                .ToListAsync();
            return Results.Ok(new PeoplePage(rows.Select(x => new PersonRowDto(x.Id, Cpf.Format(x.Cpf), x.Name, x.Phone,
                x.PhotoUpdatedAtUtc is not null, Mapping.Utc(x.CreatedAtUtc), Mapping.Utc(x.LastVisitAtUtc), x.Visits)).ToList(), total));
        });

        admin.MapGet("/{id:guid}", async (Guid id, PortalDbContext db) =>
        {
            var x = await db.People.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
            if (x is null) return Results.NotFound();
            var visits = await db.AccessRequests.AsNoTracking().Include(r => r.Office)
                .Where(r => r.PersonId == id).OrderByDescending(r => r.CreatedAtUtc).Take(200).ToListAsync();
            var events = await db.AccessEvents.AsNoTracking()
                .Where(e => e.PersonId == id).OrderByDescending(e => e.OccurredAtUtc).Take(400).ToListAsync();
            var officeNames = await db.Offices.AsNoTracking().ToDictionaryAsync(o => o.Id, o => o.Name);
            return Results.Ok(new PersonDetailDto(x.Id, Cpf.Format(x.Cpf), x.Name, x.Phone,
                x.PhotoUpdatedAtUtc is not null, Mapping.Utc(x.PhotoUpdatedAtUtc), Mapping.Utc(x.ConsentAtUtc),
                Mapping.Utc(x.CreatedAtUtc), x.CreatedByName, Mapping.Utc(x.LastVisitAtUtc),
                visits.Select(r => new PersonVisitDto(r.Id, r.Office?.Name ?? "", r.Origin.ToString(), r.Status.ToString(),
                    Mapping.Utc(r.CreatedAtUtc), Mapping.Utc(r.EnteredAtUtc), Mapping.Utc(r.ExitedAtUtc), r.CreatedByName, r.DecidedByName)).ToList(),
                events.Select(e => new AccessEventDto(e.Direction.ToString(), e.TurnstileName,
                    officeNames.GetValueOrDefault(e.OfficeId, ""), Mapping.Utc(e.OccurredAtUtc))).ToList()));
        });

        admin.MapGet("/{id:guid}/photo", async (Guid id, PortalDbContext db, HttpContext http) =>
        {
            var photo = await db.PersonPhotos.AsNoTracking().FirstOrDefaultAsync(x => x.PersonId == id);
            if (photo is null) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(photo.Bytes, photo.ContentType);
        });

        admin.MapPut("/{id:guid}", async (Guid id, SavePersonRequest req, PortalDbContext db) =>
        {
            var person = await db.People.FindAsync(id);
            if (person is null) return Results.NotFound();
            person.Name = AccessRequestService.RequireName(req.Name);
            person.Phone = AccessRequestService.Clean(req.Phone, 40);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        admin.MapDelete("/{id:guid}/photo", async (Guid id, PortalDbContext db) =>
        {
            var person = await db.People.FindAsync(id);
            if (person is null) return Results.NotFound();
            await db.PersonPhotos.Where(x => x.PersonId == id).ExecuteDeleteAsync();
            person.PhotoUpdatedAtUtc = null;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // LGPD: eliminação do cadastro a pedido do titular.
        admin.MapDelete("/{id:guid}", async (Guid id, PortalDbContext db, CancellationToken ct) =>
        {
            if (!await db.People.AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            return await PeopleRules.EraseAsync(db, id, ct)
                ? Results.NoContent()
                : Results.Problem("Essa pessoa tem um acesso em andamento (pedido aberto ou dentro do prédio). Apague depois que ela sair.", statusCode: 409);
        });
    }
}
