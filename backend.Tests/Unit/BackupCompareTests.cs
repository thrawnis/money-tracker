using MoneyTracker.Models;
using MoneyTracker.Services;
using Xunit;

namespace MoneyTracker.Tests.Unit;

public class BackupCompareTests
{
    private static BackupSnapshot Snap(int idBase, decimal amount = -12.5m, string tag = "Trip") => new()
    {
        UserId = "u",
        Categories = [new BCategory(idBase + 1, null, "Food", true), new BCategory(idBase + 2, idBase + 1, "Dining")],
        Payees = [new BPayee(idBase + 3, "Cafe", null, false)],
        Tags = [new BTag(idBase + 4, tag, false)],
        Accounts = [new BAccount(idBase + 5, "Checking", AccountType.Checking, 100m, null, null, null, null, true, DateTime.UnixEpoch, null, [])],
        Transactions =
        [
            new BTransaction(idBase + 6, idBase + 5, new DateOnly(2026, 5, 1), null, null, idBase + 3, idBase + 2, "lunch", amount,
                TransactionStatus.Cleared, false, null, null, null, [], null, DateTime.UnixEpoch, DateTime.UnixEpoch, false, [idBase + 4]),
        ],
    };

    [Fact]
    public void Same_content_with_different_ids_matches() =>
        Assert.Empty(BackupCompare.Differences(Snap(0), Snap(1000)));

    [Fact]
    public void A_changed_amount_is_reported_without_details()
    {
        var d = BackupCompare.Differences(Snap(0), Snap(1000, amount: -13m));
        Assert.Contains(d, x => x.Contains("transaction"));
        Assert.DoesNotContain(d, x => x.Contains("lunch") || x.Contains("13"));
    }

    [Fact]
    public void A_lost_tag_is_reported() =>
        Assert.NotEmpty(BackupCompare.Differences(Snap(0), Snap(1000, tag: "Other")));

    [Fact]
    public void A_missing_transaction_is_reported()
    {
        var restored = Snap(1000) with { Transactions = [] };
        Assert.Contains(BackupCompare.Differences(Snap(0), restored), x => x.StartsWith("transactions:"));
    }
}
