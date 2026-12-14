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
using Inventory.Application.Users;
using Inventory.Domain.Users;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Cryptography;
using System.Text;

[ApiController, Route("api/recovery"), EnableRateLimiting("credentials")]
public sealed class RecoveryController(InventoryDbContext db, IUserPasswords passwords,
    IDataProtectionProvider provider) : ControllerBase
{
    public sealed record IssueInput([Required,StringLength(128)] string Password);
    public sealed record RedeemInput([Required,StringLength(1024)] string Code,
        [Required,StringLength(128, MinimumLength = 12)] string Replacement);

    private ITimeLimitedDataProtector Protector => provider.CreateProtector("Inventory.Recovery.v1").ToTimeLimitedDataProtector();

    [HttpPost("issue"),Authorize]
    public async Task<IActionResult> Issue(IssueInput input,CancellationToken token)
    {
        var id = Guid.Parse(User.FindFirstValue(InventoryJwt.SubjectClaim)!);
        var user = await db.Set<InventoryUser>().AsNoTracking().SingleAsync(x => x.Id == id,token);
        if (passwords.Verify(user.PasswordHash,input.Password) == PasswordVerification.Invalid) return BadRequest();
        Response.Headers.CacheControl = "no-store";
        return Ok(new { code = Protector.Protect($"{id:N}.{Fingerprint(user.PasswordHash)}", TimeSpan.FromDays(30)) });
    }

    private static string Fingerprint(string hash) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash)));

    [HttpPost("redeem"),AllowAnonymous]
    public async Task<IActionResult> Redeem(RedeemInput input,CancellationToken token)
    {
        string value;
        try { value = Protector.Unprotect(input.Code.Trim()); }
        catch (CryptographicException) { return BadRequest(); }
        catch (FormatException) { return BadRequest(); }
        var parts = value.Split('.');
        if (parts.Length != 2 || !Guid.TryParseExact(parts[0],"N",out var id)) return BadRequest();
        var user = await db.Set<InventoryUser>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id,token);
        if (user is null || Fingerprint(user.PasswordHash) != parts[1]) return BadRequest();
        var hash = passwords.Hash(input.Replacement);
        var changed = await db.Set<InventoryUser>().Where(x => x.Id == id && x.PasswordHash == user.PasswordHash)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.PasswordHash,hash),token);
        return changed == 1 ? NoContent() : BadRequest();
    }
}
