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

[ApiController]
[Authorize]
[Route("api/accounts/{accountId}/transactions")]
public class TransactionsController(
    AppDbContext db,
    IEncryptionService encryption,
    UserManager<ApplicationUser> userManager,
    IAuditService audit,
    CheckpointService checkpoints) : ControllerBase
{
    private string? GetUserId() => User.FindFirstValue(ClaimTypes.NameIdentifier);

    private async Task<bool> AccountBelongsToUser(int accountId, string userId) =>
        await db.Accounts.AnyAsync(a => a.Id == accountId && a.UserId == userId);

    /// <summary>
    /// Removes a payee that no longer has anything pointing at it, so renaming
    /// the payee on a one-off transaction doesn't leave a dead entry behind.
    ///
    /// Deliberately conservative: a payee carrying user-authored configuration
    /// is KEPT even when no transaction references it. A default category is a
    /// deliberate setting, and PayeeMappingRule.TargetPayeeId cascades — so
    /// auto-deleting here would silently destroy import rules the user built.
    /// Genuinely unwanted payees are removed explicitly from the Payees page.
    /// </summary>
    private async Task CleanUpOrphanedPayeeAsync(int? payeeId)
    {
        if (!payeeId.HasValue) return;

        // "In use" includes scheduled transactions — their Payee FK is SetNull
        // on delete, so removing the payee would silently strip it from every
        // future auto-posted occurrence.
        bool stillInUse = await db.Transactions.AnyAsync(t => t.PayeeId == payeeId)
            || await db.ScheduledTransactions.AnyAsync(s => s.PayeeId == payeeId);
        if (stillInUse) return;

        var payee = await db.Payees.FindAsync(payeeId.Value);
        if (payee is null) return;

        if (payee.DefaultCategoryId.HasValue) return;
        if (await db.PayeeMappingRules.AnyAsync(r => r.TargetPayeeId == payeeId)) return;

        db.Payees.Remove(payee);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Verifies that all FK references in the DTO belong to the calling user,
    /// and that Splits (if present) are internally consistent.
    /// Returns an error message, or null when everything checks out.
    /// </summary>
    private async Task<string?> ValidateReferences(TransactionDto dto, string userId)
    {
        if (dto.PayeeId.HasValue &&
            !await db.Payees.AnyAsync(p => p.Id == dto.PayeeId.Value && p.UserId == userId))
            return "Payee not found.";

        if (dto.CategoryId.HasValue &&
            !await db.Categories.AnyAsync(c => c.Id == dto.CategoryId.Value && c.UserId == userId))
            return "Category not found.";

        if (dto.TransferTransactionId.HasValue &&
            !await db.Transactions.AnyAsync(t => t.Id == dto.TransferTransactionId.Value && t.Account.UserId == userId))
            return "Linked transfer transaction not found.";

        if (dto.Splits is { Count: > 0 })
        {
            if (dto.TransferTransactionId.HasValue)
                return "Splits are not supported on transfer transactions.";

            foreach (var split in dto.Splits)
            {
                if (split.CategoryId.HasValue &&
                    !await db.Categories.AnyAsync(c => c.Id == split.CategoryId.Value && c.UserId == userId))
                    return "Split category not found.";
            }

            if (dto.Splits.Sum(s => s.Amount) != dto.Amount)
                return "Split amounts must add up to the transaction total.";
        }

        if (dto.TagIds is { Count: > 0 })
        {
            var ids = dto.TagIds.Distinct().ToList();
            if (await db.Tags.CountAsync(t => ids.Contains(t.Id) && t.UserId == userId) != ids.Count)
                return "Tag not found.";
        }

        return null;
    }

    /// <summary>Replaces a transaction's tags (call inside the save's DB transaction; ids already validated).</summary>
    private async Task ReplaceTagsAsync(int transactionId, List<int>? tagIds)
    {
        if (tagIds is null) return;
        var existing = await db.TransactionTags.Where(x => x.TransactionId == transactionId).ToListAsync();
        db.TransactionTags.RemoveRange(existing);
        foreach (var tagId in tagIds.Distinct())
            db.TransactionTags.Add(new TransactionTag { TransactionId = transactionId, TagId = tagId });
    }

    private object MapTransaction(Transaction tx, string dek, decimal? runningBalance = null, bool needsReview = false) => new
    {
        id                    = tx.Id,
        // Added after a reconciliation checkpoint but dated on or before it (see CheckpointService).
        needsReview           = needsReview,
        accountId             = tx.AccountId,
        date                  = tx.Date,
        postDate              = tx.PostDate,
        checkNumber           = encryption.Decrypt(tx.CheckNumberEncrypted, dek),
        payeeId               = tx.PayeeId,
        payee                 = tx.Payee is null ? null : new
        {
            id   = tx.Payee.Id,
            name = encryption.Decrypt(tx.Payee.NameEncrypted, dek),
        },
        categoryId            = tx.CategoryId,
        category              = tx.Category is null ? null : new
        {
            id       = tx.Category.Id,
            name     = encryption.Decrypt(tx.Category.NameEncrypted, dek),
            parentId = tx.Category.ParentId,
        },
        memo                  = encryption.Decrypt(tx.MemoEncrypted, dek),
        tags                  = tx.TransactionTags
            .Where(tt => tt.Tag is not null)
            .Select(tt => new { id = tt.TagId, name = encryption.Decrypt(tt.Tag.NameEncrypted, dek) })
            .OrderBy(t => t.name, StringComparer.OrdinalIgnoreCase).ToList(),
        amount                = tx.Amount,
        status                = tx.Status,
        isVoided              = tx.IsVoided,
        transferTransactionId = tx.TransferTransactionId,
        transferAccountId     = tx.TransferAccountId,
        scheduledTransactionId = tx.ScheduledTransactionId,
        // "interest" / "escrow": a charge the app adds to a loan for a payment (LoanService).
        loanChargeKind = tx.LoanChargeKind,
        // What the file / bank said when it was imported (null for hand-entered ones).
        imported              = tx.ImportedAt is null ? null : new
        {
            payee      = encryption.Decrypt(tx.ImportedPayeeEncrypted, dek),
            memo       = encryption.Decrypt(tx.ImportedMemoEncrypted, dek),
            date       = tx.ImportedDate,
            amount     = tx.ImportedAmount,
            source     = encryption.Decrypt(tx.ImportSourceEncrypted, dek),
            externalId = tx.ImportExternalId,
            at         = tx.ImportedAt,
        },
        splits                = tx.Splits.Count == 0 ? null : tx.Splits.Select(s => new
        {
            id         = s.Id,
            categoryId = s.CategoryId,
            category   = s.Category is null ? null : new
            {
                id       = s.Category.Id,
                name     = encryption.Decrypt(s.Category.NameEncrypted, dek),
                parentId = s.Category.ParentId,
            },
            amount = s.Amount,
            memo   = encryption.Decrypt(s.MemoEncrypted, dek),
        }),
        runningBalance,
        createdAt             = tx.CreatedAt,
        updatedAt             = tx.UpdatedAt,
    };

    [HttpGet]
    public async Task<IActionResult> GetByAccount(
        int accountId,
        [FromQuery] DateOnly?  from,
        [FromQuery] DateOnly?  to,
        [FromQuery] decimal?   amountMin,
        [FromQuery] decimal?   amountMax,
        [FromQuery] int?       payeeId,
        [FromQuery] string?    payeeName,     // wildcard: * and ? supported
        [FromQuery] int?       categoryId,    // matches category or any child subcategory
        [FromQuery] int?       tagId,
        [FromQuery] string?    memo,          // wildcard
        [FromQuery] string?    checkNumber,   // wildcard
        [FromQuery] bool?      uncategorized, // true = no category assigned
        [FromQuery] TransactionStatus? status,
        [FromQuery] bool?      voided,        // true = voided only, false = exclude voided
        [FromQuery] string     sortBy  = "date",
        [FromQuery] string     sortDir = "desc",
        [FromQuery] int        page     = 1,
        [FromQuery] int        pageSize = 100)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await AccountBelongsToUser(accountId, userId)) return NotFound();

        // page=0 would make Skip() throw (500); clamp instead of erroring.
        page     = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 1000);   // REGISTER_PAGE_SIZE allows up to 1000

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();
        var dek = user.EncryptedDataKey;

        // ── SQL filters (plaintext columns) ───────────────────────────────────
        var query = db.Transactions
            .Where(t => t.AccountId == accountId)
            .Include(t => t.Payee)
            .Include(t => t.Category)
            .Include(t => t.Splits).ThenInclude(s => s.Category)
            .Include(t => t.TransactionTags).ThenInclude(tt => tt.Tag)
            .AsSplitQuery()
            .AsQueryable();

        if (tagId.HasValue) query = query.Where(t => t.TransactionTags.Any(x => x.TagId == tagId.Value));

        if (from.HasValue)        query = query.Where(t => t.Date >= from.Value);
        if (to.HasValue)          query = query.Where(t => t.Date <= to.Value);
        if (amountMin.HasValue)   query = query.Where(t => t.Amount >= amountMin.Value);
        if (amountMax.HasValue)   query = query.Where(t => t.Amount <= amountMax.Value);
        if (payeeId.HasValue)     query = query.Where(t => t.PayeeId == payeeId.Value);
        if (categoryId.HasValue)  query = query.Where(t =>
            t.CategoryId == categoryId.Value || t.Category!.ParentId == categoryId.Value ||
            t.Splits.Any(s => s.CategoryId == categoryId.Value || s.Category!.ParentId == categoryId.Value));
        if (uncategorized == true) query = query.Where(t => t.CategoryId == null && !t.Splits.Any());
        if (status.HasValue)      query = query.Where(t => t.Status == status.Value);
        // Voided rows stay in the register by default (dimmed, "as if it never
        // happened financially") — this filter is opt-in either direction:
        // voided=true isolates them, voided=false hides them, omitted shows both.
        if (voided.HasValue)      query = query.Where(t => t.IsVoided == voided.Value);

        // ── Paging strategy ───────────────────────────────────────────────────
        // Filtering or sorting on an encrypted column can only happen after
        // decryption, which forces the whole account history into memory. When
        // the request touches none of those — the overwhelmingly common case,
        // including the plain unfiltered register — sort and page in SQL
        // instead, so opening an account with 50k transactions transfers one
        // page rather than every row.
        bool needsDecryptedFilter = !string.IsNullOrWhiteSpace(payeeName)
            || !string.IsNullOrWhiteSpace(memo)
            || !string.IsNullOrWhiteSpace(checkNumber);

        var sortKey = sortBy.ToLowerInvariant();
        bool needsDecryptedSort = sortKey is "payee" or "category" or "memo";
        bool asc = sortDir.Equals("asc", StringComparison.OrdinalIgnoreCase);

        List<Transaction> loaded;
        int total;

        if (!needsDecryptedFilter && !needsDecryptedSort)
        {
            total = await query.CountAsync();

            // Id tie-break matches the running-balance window function's
            // ORDER BY exactly, so the Balance column reads monotonically even
            // when rows share both effective date and CreatedAt.
            IOrderedQueryable<Transaction> ordered = sortKey switch
            {
                "amount" => asc
                    ? query.OrderBy(t => t.Amount).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id)
                    : query.OrderByDescending(t => t.Amount).ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id),
                "status" => asc
                    ? query.OrderBy(t => t.Status).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id)
                    : query.OrderByDescending(t => t.Status).ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id),
                _ => asc // "date" (default)
                    ? query.OrderBy(t => t.PostDate ?? t.Date).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id)
                    : query.OrderByDescending(t => t.PostDate ?? t.Date).ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id),
            };

            loaded = await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        }
        else
        {
            loaded = await query.ToListAsync();

            // ── In-memory filters (encrypted columns) ─────────────────────────────
            if (!string.IsNullOrWhiteSpace(payeeName))
            {
                var rx = WildcardPattern.Build(payeeName);
                loaded = loaded.Where(t =>
                    t.Payee is not null &&
                    WildcardPattern.Matches(rx, encryption.Decrypt(t.Payee.NameEncrypted, dek))).ToList();
            }

            if (!string.IsNullOrWhiteSpace(memo))
            {
                var rx = WildcardPattern.Build(memo);
                loaded = loaded.Where(t =>
                    WildcardPattern.Matches(rx, encryption.Decrypt(t.MemoEncrypted, dek))).ToList();
            }

            if (!string.IsNullOrWhiteSpace(checkNumber))
            {
                var rx = WildcardPattern.Build(checkNumber);
                loaded = loaded.Where(t =>
                    WildcardPattern.Matches(rx, encryption.Decrypt(t.CheckNumberEncrypted, dek))).ToList();
            }

            // ── Sort ──────────────────────────────────────────────────────────────
            loaded = sortKey switch
            {
                "payee"    => asc
                    ? loaded.OrderBy(t => encryption.Decrypt(t.Payee?.NameEncrypted, dek)).ThenBy(t => t.CreatedAt).ToList()
                    : loaded.OrderByDescending(t => encryption.Decrypt(t.Payee?.NameEncrypted, dek)).ThenByDescending(t => t.CreatedAt).ToList(),
                "category" => asc
                    ? loaded.OrderBy(t => encryption.Decrypt(t.Category?.NameEncrypted, dek)).ThenBy(t => t.CreatedAt).ToList()
                    : loaded.OrderByDescending(t => encryption.Decrypt(t.Category?.NameEncrypted, dek)).ThenByDescending(t => t.CreatedAt).ToList(),
                "memo"     => asc
                    ? loaded.OrderBy(t => encryption.Decrypt(t.MemoEncrypted, dek)).ThenBy(t => t.CreatedAt).ToList()
                    : loaded.OrderByDescending(t => encryption.Decrypt(t.MemoEncrypted, dek)).ThenByDescending(t => t.CreatedAt).ToList(),
                "amount"   => asc
                    ? loaded.OrderBy(t => t.Amount).ThenBy(t => t.CreatedAt).ToList()
                    : loaded.OrderByDescending(t => t.Amount).ThenByDescending(t => t.CreatedAt).ToList(),
                "status"   => asc
                    ? loaded.OrderBy(t => t.Status).ThenBy(t => t.CreatedAt).ToList()
                    : loaded.OrderByDescending(t => t.Status).ThenByDescending(t => t.CreatedAt).ToList(),
                _          => asc  // "date" (default)
                    // Id tie-break matches the running-balance window function's
                    // ORDER BY exactly, so the Balance column reads monotonically
                    // even when rows share both effective date and CreatedAt.
                    ? loaded.OrderBy(t => t.PostDate ?? t.Date).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id).ToList()
                    : loaded.OrderByDescending(t => t.PostDate ?? t.Date).ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).ToList(),
            };

            total = loaded.Count;
            loaded = loaded.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        }

        // ── Running balances ──────────────────────────────────────────────────
        // Always computed over the FULL account history in effective-date order,
        // independent of active filters, sort, or pagination — so each row shows
        // its true historical balance and the header total is always correct.
        //
        // Computed as a cumulative SUM window function in Postgres rather than a
        // foreach loop in .NET: the database can execute this far more
        // efficiently than pulling every row into app memory and summing there,
        // which matters once an account's history grows into the thousands+.
        // {accountId} is interpolated into a FormattableString, so EF parameterizes
        // it (not string-concatenated) — safe from SQL injection.
        var openingBalance = await db.Accounts
            .Where(a => a.Id == accountId)
            .Select(a => a.OpeningBalance)
            .FirstAsync();

        // Voided rows still get a row here (and stay visible in the register)
        // but contribute 0 to the running sum — they're excluded "as if they
        // never happened" rather than being dropped from the query entirely.
        var balanceRows = await db.Database.SqlQuery<BalanceRow>($"""
            SELECT
                t."Id" AS "Id",
                a."OpeningBalance" + SUM(CASE WHEN t."IsVoided" THEN 0 ELSE t."Amount" END) OVER (
                    ORDER BY COALESCE(t."PostDate", t."Date"), t."CreatedAt", t."Id"
                    ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
                ) AS "RunningBalance",
                COALESCE(t."PostDate", t."Date") AS "EffectiveDate"
            FROM "Transactions" t
            JOIN "Accounts" a ON a."Id" = t."AccountId"
            WHERE t."AccountId" = {accountId}
            ORDER BY COALESCE(t."PostDate", t."Date"), t."CreatedAt", t."Id"
            """).ToListAsync();

        var balances = balanceRows.ToDictionary(r => r.Id, r => r.RunningBalance);

        // Header balance is "as of today" — same rule as the Accounts page and
        // Dashboard, so all three always agree. Rows dated in the future still
        // get running balances (their projected value), they just don't count
        // toward the headline number. balanceRows is already ordered ascending,
        // so the last row on or before today is the correct "as of today" value.
        var balanceToday = UserClock.Today(user);
        var currentBalance = balanceRows
            .Where(r => r.EffectiveDate <= balanceToday)
            .Select(r => (decimal?)r.RunningBalance)
            .LastOrDefault() ?? openingBalance;

        var flagged = await checkpoints.FlaggedIdsAsync(user.Id, accountId);
        var items = loaded
            .Select(t => MapTransaction(t, dek, balances.GetValueOrDefault(t.Id), flagged.Contains(t.Id)))
            .ToList();

        // A balance-only bank-synced account's headline balance is the bank's
        // reported value; row running balances still add up its transactions.
        var reported = (await ReportedBalances.ForUserAsync(db, user.Id)).GetValueOrDefault(accountId);
        if (reported is not null) currentBalance = reported.Balance;

        return Ok(new { total, page, pageSize, currentBalance, balanceAsOf = reported?.Date, items });
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int accountId, int id)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await AccountBelongsToUser(accountId, userId)) return NotFound();

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();

        var tx = await db.Transactions
            .Include(t => t.Payee)
            .Include(t => t.Category)
            .Include(t => t.Splits).ThenInclude(s => s.Category)
            .Include(t => t.TransactionTags).ThenInclude(tt => tt.Tag)
            .FirstOrDefaultAsync(t => t.Id == id && t.AccountId == accountId);

        return tx is null ? NotFound() : Ok(MapTransaction(tx, user.EncryptedDataKey));
    }

    [HttpPost]
    public async Task<IActionResult> Create(int accountId, TransactionDto dto)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await AccountBelongsToUser(accountId, userId)) return NotFound();

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();

        if (await ValidateReferences(dto, userId) is string refError)
            return BadRequest(new { message = refError });

        bool hasSplits = dto.Splits is { Count: > 0 };

        var tx = new Transaction
        {
            AccountId             = accountId,
            Date                  = dto.Date,
            PostDate              = dto.PostDate,
            CheckNumberEncrypted  = encryption.Encrypt(dto.CheckNumber, user.EncryptedDataKey),
            PayeeId               = dto.PayeeId,
            CategoryId            = hasSplits ? null : dto.CategoryId,
            MemoEncrypted         = encryption.Encrypt(dto.Memo, user.EncryptedDataKey),
            Amount                = dto.Amount,
            Status                = dto.Status,
            TransferTransactionId = dto.TransferTransactionId,
            CreatedAt             = DateTime.UtcNow,
            UpdatedAt             = DateTime.UtcNow,
        };

        await using (var dbTx = await db.Database.BeginTransactionAsync())
        {
            db.Transactions.Add(tx);
            await db.SaveChangesAsync();

            if (hasSplits)
            {
                foreach (var split in dto.Splits!)
                {
                    db.TransactionSplits.Add(new TransactionSplit
                    {
                        TransactionId = tx.Id,
                        CategoryId    = split.CategoryId,
                        Amount        = split.Amount,
                        MemoEncrypted = encryption.Encrypt(split.Memo, user.EncryptedDataKey),
                    });
                }
                await db.SaveChangesAsync();
            }

            await ReplaceTagsAsync(tx.Id, dto.TagIds);
            await db.SaveChangesAsync();

            await dbTx.CommitAsync();
        }

        await db.Entry(tx).Reference(t => t.Payee).LoadAsync();
        await db.Entry(tx).Reference(t => t.Category).LoadAsync();
        await db.Entry(tx).Collection(t => t.Splits).Query().Include(s => s.Category).LoadAsync();
        await db.Entry(tx).Collection(t => t.TransactionTags).Query().Include(tt => tt.Tag).LoadAsync();

        var mapped = MapTransaction(tx, user.EncryptedDataKey);
        await audit.LogAsync("CREATE", "Transaction", tx.Id, new { accountId, date = tx.Date, amount = tx.Amount });
        return CreatedAtAction(nameof(GetById), new { accountId, id = tx.Id }, mapped);
    }

    public record BulkCategoryDto(int[] TransactionIds, int CategoryId);

    // Sets one category on many transactions in this account at once (the
    // register's bulk edit). Split transactions are skipped — their category
    // lives on each split — and reported back so the client can say so.
    [HttpPost("bulk-category")]
    public async Task<IActionResult> BulkSetCategory(int accountId, BulkCategoryDto dto)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await AccountBelongsToUser(accountId, userId)) return NotFound();
        if (dto.TransactionIds is not { Length: > 0 })
            return BadRequest(new { message = "Select at least one transaction." });
        if (dto.TransactionIds.Length > 2000)
            return BadRequest(new { message = "Too many transactions in one go (2,000 at most)." });
        if (!await db.Categories.AnyAsync(c => c.Id == dto.CategoryId && c.UserId == userId))
            return BadRequest(new { message = "Category not found." });

        var ids = dto.TransactionIds.Distinct().ToList();
        var txs = await db.Transactions
            .Where(t => t.AccountId == accountId && ids.Contains(t.Id))
            .Select(t => new { Tx = t, HasSplits = t.Splits.Any() })
            .ToListAsync();

        var updated = 0;
        foreach (var x in txs.Where(x => !x.HasSplits))
        {
            if (x.Tx.CategoryId == dto.CategoryId) continue;
            x.Tx.CategoryId = dto.CategoryId;
            x.Tx.UpdatedAt = DateTime.UtcNow;
            updated++;
        }
        await db.SaveChangesAsync();
        await audit.LogAsync("TRANSACTIONS_BULK_CATEGORY", "Account", accountId,
            new { count = updated, categoryId = dto.CategoryId });

        return Ok(new
        {
            updated,
            unchanged = txs.Count(x => !x.HasSplits) - updated,
            skippedSplits = txs.Count(x => x.HasSplits),
            notFound = ids.Count - txs.Count,
        });
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int accountId, int id, TransactionDto dto)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await AccountBelongsToUser(accountId, userId)) return NotFound();

        var tx = await db.Transactions.FirstOrDefaultAsync(t => t.Id == id && t.AccountId == accountId);
        if (tx is null) return NotFound();

        var user = await userManager.FindByIdAsync(userId);
        if (user is null) return Unauthorized();

        if (await ValidateReferences(dto, userId) is string refError)
            return BadRequest(new { message = refError });

        bool hasSplits = dto.Splits is { Count: > 0 };

        // ValidateReferences only sees dto.TransferTransactionId, which is null on
        // edits of an existing transfer (the link lives on the tracked entity) —
        // re-check here or a transfer leg could acquire splits.
        if (hasSplits && tx.TransferTransactionId.HasValue)
            return BadRequest(new { message = "Transfer transactions cannot be split." });

        // The linked leg (if any) is needed both for validation and the sync below.
        Transaction? linked = tx.TransferTransactionId.HasValue
            ? await db.Transactions.FindAsync(tx.TransferTransactionId.Value)
            : null;

        int? previousPayeeId = tx.PayeeId != dto.PayeeId ? tx.PayeeId : null;
        bool accountChanged = false;

        if (dto.TargetAccountId.HasValue && dto.TargetAccountId.Value != accountId)
        {
            if (!await AccountBelongsToUser(dto.TargetAccountId.Value, userId)) return BadRequest("Target account not found.");
            if (linked is not null && dto.TargetAccountId.Value == linked.AccountId)
                return BadRequest(new { message = "Both sides of a transfer cannot be in the same account." });
            tx.AccountId = dto.TargetAccountId.Value;
            accountChanged = true;
        }

        tx.Date                 = dto.Date;
        tx.PostDate             = dto.PostDate;
        tx.CheckNumberEncrypted = encryption.Encrypt(dto.CheckNumber, user.EncryptedDataKey);
        tx.PayeeId              = dto.PayeeId;
        tx.CategoryId           = hasSplits ? null : dto.CategoryId;
        tx.MemoEncrypted        = encryption.Encrypt(dto.Memo, user.EncryptedDataKey);
        tx.Amount               = dto.Amount;
        tx.Status               = dto.Status;
        tx.UpdatedAt            = DateTime.UtcNow;

        // Apply the edit, linked-transfer sync, split replacement, and payee
        // cleanup atomically
        await using (var dbTx = await db.Database.BeginTransactionAsync())
        {
            // Sync linked transfer transaction (amount, date, post date, and
            // memo mirror; Status deliberately does NOT — cleared/reconciled is
            // per-account state, each account reconciles against its own
            // statement). PostDate mirrors because running balances order by
            // COALESCE(PostDate, Date): letting the legs diverge would put the
            // two halves of one transfer on different effective dates. If this
            // leg moved to a different account, the linked leg's
            // TransferAccountId must follow so the pair still points at each
            // other's current accounts.
            if (linked is not null)
            {
                linked.Amount        = -tx.Amount;
                linked.Date          = tx.Date;
                linked.PostDate      = tx.PostDate;
                linked.MemoEncrypted = tx.MemoEncrypted;
                linked.UpdatedAt     = DateTime.UtcNow;
                if (accountChanged) linked.TransferAccountId = tx.AccountId;
            }

            // Replace the split set wholesale: simpler and safer than diffing,
            // and the whole edit is one atomic save from the client's point of view.
            var existingSplits = await db.TransactionSplits.Where(s => s.TransactionId == id).ToListAsync();
            db.TransactionSplits.RemoveRange(existingSplits);
            if (hasSplits)
            {
                foreach (var split in dto.Splits!)
                {
                    db.TransactionSplits.Add(new TransactionSplit
                    {
                        TransactionId = id,
                        CategoryId    = split.CategoryId,
                        Amount        = split.Amount,
                        MemoEncrypted = encryption.Encrypt(split.Memo, user.EncryptedDataKey),
                    });
                }
            }

            await ReplaceTagsAsync(id, dto.TagIds);
            await db.SaveChangesAsync();

            await CleanUpOrphanedPayeeAsync(previousPayeeId);

            await dbTx.CommitAsync();
        }

        await db.Entry(tx).Reference(t => t.Payee).LoadAsync();
        await db.Entry(tx).Reference(t => t.Category).LoadAsync();
        await db.Entry(tx).Collection(t => t.Splits).Query().Include(s => s.Category).LoadAsync();
        await db.Entry(tx).Collection(t => t.TransactionTags).Query().Include(tt => tt.Tag).LoadAsync();

        await audit.LogAsync("UPDATE", "Transaction", id, new { accountId = tx.AccountId, date = tx.Date, amount = tx.Amount });
        return Ok(MapTransaction(tx, user.EncryptedDataKey));
    }

    /// <summary>
    /// Status-only update. The register's cleared/reconciled toggle previously
    /// PUT a body containing only Status to the full Update endpoint — the other
    /// TransactionDto fields bound to their CLR defaults and silently wiped the
    /// row (date → 0001-01-01, amount → 0, payee/category/memo → null).
    /// </summary>
    [HttpPatch("{id}/status")]
    public async Task<IActionResult> UpdateStatus(int accountId, int id, StatusDto dto)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await AccountBelongsToUser(accountId, userId)) return NotFound();

        var tx = await db.Transactions.FirstOrDefaultAsync(t => t.Id == id && t.AccountId == accountId);
        if (tx is null) return NotFound();

        tx.Status    = dto.Status;
        tx.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        await audit.LogAsync("UPDATE", "Transaction", id, new { accountId, status = dto.Status.ToString() });
        return NoContent();
    }

    /// <summary>
    /// Void/un-void — keeps the row in the register but excludes it from the
    /// running balance, Reports, duplicate detection, and search. Independent
    /// of Status: un-voiding restores whatever Cleared/Reconciled state the
    /// row already had. A transfer's other leg is toggled to match, the same
    /// way Delete removes both sides — leaving one leg voided and the other
    /// not would make money vanish from one account and appear from nowhere
    /// in the other.
    /// </summary>
    [HttpPatch("{id}/void")]
    public async Task<IActionResult> UpdateVoided(int accountId, int id, VoidDto dto)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await AccountBelongsToUser(accountId, userId)) return NotFound();

        var tx = await db.Transactions.FirstOrDefaultAsync(t => t.Id == id && t.AccountId == accountId);
        if (tx is null) return NotFound();

        tx.IsVoided  = dto.IsVoided;
        tx.UpdatedAt = DateTime.UtcNow;

        if (tx.TransferTransactionId.HasValue)
        {
            var linked = await db.Transactions.FindAsync(tx.TransferTransactionId.Value);
            if (linked is not null)
            {
                linked.IsVoided  = dto.IsVoided;
                linked.UpdatedAt = DateTime.UtcNow;
            }
        }

        await db.SaveChangesAsync();

        await audit.LogAsync("UPDATE", "Transaction", id, new { accountId, isVoided = dto.IsVoided });
        return NoContent();
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int accountId, int id)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await AccountBelongsToUser(accountId, userId)) return NotFound();

        var tx = await db.Transactions.FirstOrDefaultAsync(t => t.Id == id && t.AccountId == accountId);
        if (tx is null) return NotFound();

        int? payeeId = tx.PayeeId;
        int? linkedTransferId = tx.TransferTransactionId;

        // Delete the transaction, its transfer pair, and orphaned payee atomically
        await using (var dbTx = await db.Database.BeginTransactionAsync())
        {
            db.Transactions.Remove(tx);

            if (linkedTransferId.HasValue)
            {
                var linked = await db.Transactions.FindAsync(linkedTransferId.Value);
                if (linked is not null) db.Transactions.Remove(linked);
            }

            await db.SaveChangesAsync();

            await CleanUpOrphanedPayeeAsync(payeeId);

            await dbTx.CommitAsync();
        }

        await audit.LogAsync("DELETE", "Transaction", id, new { accountId });
        return NoContent();
    }

}

public record TransactionDto(
    DateOnly          Date,
    DateOnly?         PostDate,
    string?           CheckNumber,
    int?              PayeeId,
    int?              CategoryId,
    string?           Memo,
    decimal           Amount,
    TransactionStatus Status,
    int?              TransferTransactionId,
    int?              TargetAccountId,
    List<SplitDto>?   Splits = null,
    // Null leaves the transaction's tags as they are; a list replaces them.
    List<int>?        TagIds = null);

public record SplitDto(int? CategoryId, decimal Amount, string? Memo);
public record StatusDto(TransactionStatus Status);
public record VoidDto(bool IsVoided);

// Keyless projection for the running-balance window-function query — has no
// corresponding entity/table, only used with Database.SqlQuery<BalanceRow>.
public record BalanceRow(int Id, decimal RunningBalance, DateOnly EffectiveDate);
