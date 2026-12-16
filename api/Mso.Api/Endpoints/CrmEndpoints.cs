using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Mso.Api.Data;
using Mso.Api.Domain;
using Mso.Api.Security;

namespace Mso.Api.Endpoints;

/// <summary>Dados de um cliente do espaço autenticado.</summary>
public sealed record ClientDto : IValidatedRequest
{
    [Required, StringLength(120, MinimumLength = 1)]
    public string Name { get; init; } = string.Empty;

    [StringLength(50)]
    public string? Phone { get; init; }

    [EmailAddress, StringLength(254)]
    public string? Email { get; init; }

    [StringLength(2000)]
    public string? Notes { get; init; }
}

/// <summary>Dados de um compromisso da agenda.</summary>
public sealed record AppointmentDto : IValidatedRequest
{
    public Guid? ClientId { get; init; }

    [Required, StringLength(200, MinimumLength = 1)]
    public string Title { get; init; } = string.Empty;

    public DateTime StartsAt { get; init; }
    public DateTime EndsAt { get; init; }

    [StringLength(2000)]
    public string? Notes { get; init; }
}

public static class CrmEndpoints
{
    public static void MapCrm(this WebApplication app)
    {
        var clients = app.MapGroup("/api/clients")
            .RequireAuthorization()
            .AddEndpointFilterFactory(RequestValidationFilter.Create);

        clients.MapGet("/", async (MsoDbContext db, string? q) =>
            await db.Clients.Where(c => q == null || c.Name.ToLower().Contains(q.ToLower()))
                .OrderBy(c => c.Name).Take(200).ToListAsync());

        clients.MapPost("/", async (ClientDto d, MsoDbContext db, TenantContext t) =>
        {
            var c = new Client { TenantId = t.TenantId, Name = d.Name, Phone = d.Phone, Email = d.Email, Notes = d.Notes };
            db.Clients.Add(c); await db.SaveChangesAsync();
            return Results.Created($"/api/clients/{c.Id}", c);
        });

        clients.MapPut("/{id:guid}", async (Guid id, ClientDto d, MsoDbContext db) =>
        {
            var c = await db.Clients.FindAsync(id);
            if (c == null) return Results.NotFound();
            c.Name = d.Name; c.Phone = d.Phone; c.Email = d.Email; c.Notes = d.Notes;
            await db.SaveChangesAsync(); return Results.Ok(c);
        });

        clients.MapDelete("/{id:guid}", async (Guid id, MsoDbContext db) =>
        {
            var c = await db.Clients.FindAsync(id);
            if (c == null) return Results.NotFound();
            db.Clients.Remove(c); await db.SaveChangesAsync(); return Results.NoContent();
        });

        var appts = app.MapGroup("/api/appointments")
            .RequireAuthorization()
            .AddEndpointFilterFactory(RequestValidationFilter.Create);

        appts.MapGet("/", async (MsoDbContext db, DateTime? from, DateTime? to) =>
            await db.Appointments
                .Where(a => (from == null || a.StartsAt >= from) && (to == null || a.StartsAt <= to))
                .OrderBy(a => a.StartsAt).Take(500).ToListAsync());

        appts.MapPost("/", async (AppointmentDto d, MsoDbContext db, TenantContext t) =>
        {
            if (d.StartsAt == default || d.EndsAt == default)
                return Results.BadRequest(new { error = "Informe o início e o fim do compromisso." });
            if (d.EndsAt <= d.StartsAt) return Results.BadRequest(new { error = "O fim deve ser depois do início." });
            if (d.ClientId != null && !await db.Clients.AnyAsync(c => c.Id == d.ClientId))
                return Results.BadRequest(new { error = "Cliente não encontrado." });
            if (await Conflicts(db, d.StartsAt, d.EndsAt, null))
                return Results.Conflict(new { error = "Já existe um compromisso nesse horário." });
            var a = new Appointment { TenantId = t.TenantId, ClientId = d.ClientId, Title = d.Title,
                StartsAt = d.StartsAt.ToUniversalTime(), EndsAt = d.EndsAt.ToUniversalTime(), Notes = d.Notes };
            db.Appointments.Add(a); await db.SaveChangesAsync();
            return Results.Created($"/api/appointments/{a.Id}", a);
        });

        appts.MapPut("/{id:guid}", async (Guid id, AppointmentDto d, MsoDbContext db) =>
        {
            var a = await db.Appointments.FindAsync(id);
            if (a == null) return Results.NotFound();
            if (d.StartsAt == default || d.EndsAt == default)
                return Results.BadRequest(new { error = "Informe o início e o fim do compromisso." });
            if (d.EndsAt <= d.StartsAt) return Results.BadRequest(new { error = "O fim deve ser depois do início." });
            if (d.ClientId != null && !await db.Clients.AnyAsync(c => c.Id == d.ClientId))
                return Results.BadRequest(new { error = "Cliente não encontrado." });
            if (await Conflicts(db, d.StartsAt, d.EndsAt, id))
                return Results.Conflict(new { error = "Já existe um compromisso nesse horário." });
            a.ClientId = d.ClientId; a.Title = d.Title; a.Notes = d.Notes;
            a.StartsAt = d.StartsAt.ToUniversalTime(); a.EndsAt = d.EndsAt.ToUniversalTime();
            await db.SaveChangesAsync(); return Results.Ok(a);
        });

        appts.MapPost("/{id:guid}/confirm", async (Guid id, MsoDbContext db) =>
        {
            var a = await db.Appointments.FindAsync(id);
            if (a == null) return Results.NotFound();
            a.Status = AppointmentStatus.Confirmed; await db.SaveChangesAsync(); return Results.Ok(a);
        });

        appts.MapDelete("/{id:guid}", async (Guid id, MsoDbContext db) =>
        {
            var a = await db.Appointments.FindAsync(id);
            if (a == null) return Results.NotFound();
            db.Appointments.Remove(a); await db.SaveChangesAsync(); return Results.NoContent();
        });
    }

    private static Task<bool> Conflicts(MsoDbContext db, DateTime start, DateTime end, Guid? ignoreId) =>
        db.Appointments.AnyAsync(a => a.Id != ignoreId && a.Status != AppointmentStatus.Cancelled
            && a.StartsAt < end.ToUniversalTime() && a.EndsAt > start.ToUniversalTime());
}
