using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Inventory.API.Authentication;
using Inventory.Domain.Catalog;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.API.Controllers;
using Inventory.Domain.Users;
using Inventory.Application.Users;
using Microsoft.AspNetCore.RateLimiting;

public sealed partial class OperationsController
{
    [HttpGet("team")]
    public async Task<IActionResult> Team(CancellationToken token) =>
        Ok(await (from member in db.Set<Membership>()
            join user in db.Set<InventoryUser>() on member.UserId equals user.Id
            where member.UserId == Actor || member.OwnerId == Actor
            select new { member.OwnerId, member.UserId, member.Role, member.Organization, member.Accepted,
                member.Version, user.Username }).ToListAsync(token));

    public sealed record Invitation([Required, EmailAddress, StringLength(254)] string Email,
        [Required, StringLength(80)] string Organization, [Required] string Role, Guid Version);

    [HttpPost("team")]
    public async Task<IActionResult> Invite(Invitation input, CancellationToken token)
    {
        if (Actor != Owner) return Forbid();
        if (input.Role is not ("Manager" or "Viewer" or "Operator" or "Revoked")) return BadRequest();
        var email = input.Email.Trim().ToUpperInvariant();
        var id = await db.Set<InventoryUser>().Where(x => x.NormalizedEmail == email)
            .Select(x => x.Id).SingleOrDefaultAsync(token);
        if (id == Guid.Empty || id == Actor) return BadRequest();
        var member = await db.Set<Membership>().FindAsync([Actor,id], token);
        if ((member?.Version ?? Guid.Empty) != input.Version) return StatusCode(412);
        if (member is null)
        {
            member = new Membership { OwnerId = Actor, UserId = id };
            db.Add(member);
        }
        member.Organization = input.Organization.Trim();
        member.Role = input.Role;
        member.Accepted = false;
        member.Version = Guid.NewGuid();
        return await Commit("Team " + input.Role, id, token);
    }

    [HttpPost("team/{id:guid}/accept")]
    public async Task<IActionResult> Accept(Guid id, [FromBody] Guid version, CancellationToken token)
    {
        var member = await db.Set<Membership>().FindAsync([id,Actor], token);
        if (member is null || member.Role == "Revoked" || member.Version != version) return Conflict();
        member.Accepted = true;
        member.Version = Guid.NewGuid();
        db.Add(new InventoryEvent { OwnerId = id, ActorId = Actor, Id = Guid.CreateVersion7(),
            Action = "Invitation accepted", TargetId = Actor });
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException) { return StatusCode(412); }
        return NoContent();
    }

    public sealed record PasswordInput([Required, StringLength(128)] string Current,
        [Required, StringLength(128, MinimumLength = 12)] string Replacement);

    [HttpPost("password"), EnableRateLimiting("credentials")]
    public async Task<IActionResult> Password(PasswordInput input, [FromServices] IUserPasswords passwords, CancellationToken token)
    {
        var user = await db.Set<InventoryUser>().AsNoTracking().SingleAsync(x => x.Id == Actor, token);
        if (passwords.Verify(user.PasswordHash, input.Current) == PasswordVerification.Invalid) return BadRequest();
        var hash = passwords.Hash(input.Replacement);
        var changed = await db.Set<InventoryUser>().Where(x => x.Id == Actor && x.PasswordHash == user.PasswordHash)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.PasswordHash, hash), token);
        return changed == 1 ? NoContent() : Conflict();
    }

    [HttpGet("audit")]
    public async Task<IActionResult> Audit(CancellationToken token, [Range(1,1000000)] int page = 1)
    {
        if (!Financial) return Forbid();
        return Ok(await db.Set<InventoryEvent>().Where(x => x.OwnerId == Owner)
            .OrderByDescending(x => x.Recorded).ThenByDescending(x => x.Id)
            .Skip((page - 1) * 50).Take(50).ToListAsync(token));
    }

    [HttpGet("suppliers/{id:guid}")]
    public async Task<IActionResult> Profile(Guid id, CancellationToken token)
    {
        if (!Financial) return Forbid();
        if (!await IsSupplier(id, token)) return NotFound();
        return Ok(await db.Set<SupplierProfile>().FindAsync([Owner,id], token)
            ?? new SupplierProfile { SupplierId = id, OwnerId = Owner });
    }

    private Task<bool> IsSupplier(Guid id, CancellationToken token) => db.Set<CatalogEntry>()
        .AnyAsync(x => x.Id == id && x.OwnerId == Owner && x.Kind == CatalogKind.Supplier, token);

    [HttpPut("suppliers/{id:guid}")]
    public async Task<IActionResult> SaveProfile(Guid id, SupplierProfile input, CancellationToken token)
    {
        if (!Financial) return Forbid();
        if (!await IsSupplier(id, token)) return NotFound();
        if (input.Rating is < 0 or > 5 || input.LeadDays is < 0 or > 3650 ||
            new[] { input.LegalName,input.Phone,input.TaxNumber,input.Address,input.Email,input.Contact,input.Terms,input.Notes }
                .Any(s => s?.Length > 500 || s?.Contains('\0') == true)) return BadRequest();
        var existing = await db.Set<SupplierProfile>().FindAsync([Owner,id], token);
        if ((existing?.Version ?? Guid.Empty) != input.Version) return StatusCode(412);
        input.OwnerId = Owner;
        input.SupplierId = id;
        input.Version = Guid.NewGuid();
        if (existing is null) db.Add(input);
        else db.Entry(existing).CurrentValues.SetValues(input);
        return await Commit("Supplier updated", id, token);
    }
}
