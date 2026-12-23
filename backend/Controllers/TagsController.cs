using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MoneyTracker.Auth.Services;
using MoneyTracker.Data;
using MoneyTracker.Models;
using MoneyTracker.Services;

namespace MoneyTracker.Controllers;

/// <summary>
/// Tags: labels that cut across categories. Names are encrypted, so the
/// case-insensitive per-user uniqueness check happens in memory.
/// </summary>
[ApiController]
[Authorize]
[Route("api/tags")]
public class TagsController(
    AppDbContext db,
    IEncryptionService encryption,
    UserManager<ApplicationUser> userManager,
    IAuditService audit) : ControllerBase
{
    private string? GetUserId() => User.FindFirstValue(ClaimTypes.NameIdentifier);

    public record TagDto(string Name, bool IsTaxRelated = false);
    public record ApplyDto(int[] TransactionIds, bool Remove = false);

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var user = await userManager.FindByIdAsync(GetUserId() ?? "");
        if (user is null) return Unauthorized();
        var tags = await db.Tags.Where(t => t.UserId == user.Id)
            .Select(t => new { t.Id, t.NameEncrypted, t.IsTaxRelated, Count = t.TransactionTags.Count })
            .ToListAsync();
        return Ok(tags
            .Select(t => new { id = t.Id, name = encryption.Decrypt(t.NameEncrypted, user.EncryptedDataKey) ?? "", isTaxRelated = t.IsTaxRelated, transactionCount = t.Count })
            .OrderBy(t => t.name, StringComparer.OrdinalIgnoreCase));
    }

    private async Task<string?> DuplicateNameAsync(ApplicationUser user, string name, int? exceptId)
    {
        var all = await db.Tags.Where(t => t.UserId == user.Id && t.Id != (exceptId ?? 0))
            .Select(t => t.NameEncrypted).ToListAsync();
        return all.Any(n => string.Equals(encryption.Decrypt(n, user.EncryptedDataKey), name, StringComparison.OrdinalIgnoreCase))
            ? $"A tag named \"{name}\" already exists." : null;
    }

    private static string? Clean(string? name, out string? error)
    {
        var n = (name ?? "").Trim();
        error = n.Length == 0 ? "A tag needs a name." : n.Length > 60 ? "Tag names can be up to 60 characters." : null;
        return error is null ? n : null;
    }

    [HttpPost]
    public async Task<IActionResult> Create(TagDto dto)
    {
        var user = await userManager.FindByIdAsync(GetUserId() ?? "");
        if (user is null) return Unauthorized();
        var name = Clean(dto.Name, out var err);
        if (name is null) return BadRequest(new { message = err });
        if (await DuplicateNameAsync(user, name, null) is string dup) return Conflict(new { message = dup });

        var tag = new Tag { UserId = user.Id, NameEncrypted = encryption.Encrypt(name, user.EncryptedDataKey)!, IsTaxRelated = dto.IsTaxRelated };
        db.Tags.Add(tag);
        await db.SaveChangesAsync();
        await audit.LogAsync("CREATE", "Tag", tag.Id);
        return Ok(new { id = tag.Id, name, isTaxRelated = tag.IsTaxRelated, transactionCount = 0 });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, TagDto dto)
    {
        var user = await userManager.FindByIdAsync(GetUserId() ?? "");
        if (user is null) return Unauthorized();
        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == id && t.UserId == user.Id);
        if (tag is null) return NotFound();
        var name = Clean(dto.Name, out var err);
        if (name is null) return BadRequest(new { message = err });
        if (await DuplicateNameAsync(user, name, id) is string dup) return Conflict(new { message = dup });
        tag.NameEncrypted = encryption.Encrypt(name, user.EncryptedDataKey)!;
        tag.IsTaxRelated = dto.IsTaxRelated;
        await db.SaveChangesAsync();
        await audit.LogAsync("UPDATE", "Tag", id);
        return NoContent();
    }

    /// <summary>Deletes the tag and takes it off every transaction (the transactions stay).</summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var userId = GetUserId();
        var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == id && t.UserId == userId);
        if (tag is null) return NotFound();
        db.Tags.Remove(tag); // cascade removes TransactionTags
        await db.SaveChangesAsync();
        await audit.LogAsync("DELETE", "Tag", id);
        return NoContent();
    }

    /// <summary>Adds (or removes) this tag on many transactions at once — the register's bulk edit.</summary>
    [HttpPost("{id:int}/apply")]
    public async Task<IActionResult> Apply(int id, ApplyDto dto)
    {
        var userId = GetUserId();
        if (!await db.Tags.AnyAsync(t => t.Id == id && t.UserId == userId)) return NotFound();
        var ids = dto.TransactionIds.Distinct().ToList();
        var owned = await db.Transactions.Where(t => ids.Contains(t.Id) && t.Account.UserId == userId).Select(t => t.Id).ToListAsync();
        var already = await db.TransactionTags.Where(x => x.TagId == id && owned.Contains(x.TransactionId)).ToListAsync();
        if (dto.Remove) db.TransactionTags.RemoveRange(already);
        else
        {
            var have = already.Select(x => x.TransactionId).ToHashSet();
            foreach (var txId in owned.Where(t => !have.Contains(t)))
                db.TransactionTags.Add(new TransactionTag { TransactionId = txId, TagId = id });
        }
        await db.SaveChangesAsync();
        await audit.LogAsync(dto.Remove ? "UNTAG" : "TAG", "Tag", id, new { count = owned.Count });
        return Ok(new { updated = owned.Count });
    }
}
