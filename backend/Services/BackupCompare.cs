namespace MoneyTracker.Services;

/// <summary>
/// Compares two backup snapshots by content rather than ids — a backup and a
/// snapshot taken from a restore of it — and lists what differs. Ids change on
/// restore, so records are compared through names (account, payee, category,
/// tag) and values. Used by the restore drill (RestoreDrillService). Pure.
/// </summary>
public static class BackupCompare
{
    public static List<string> Differences(BackupSnapshot expected, BackupSnapshot actual)
    {
        var diffs = new List<string>();

        // Counts — institutions only count the ones accounts use (restore brings back just those).
        var ec = expected.Counts(); var ac = actual.Counts();
        foreach (var key in ec.Keys.Union(ac.Keys).Where(k => k != "institutions"))
        {
            var e = ec.GetValueOrDefault(key); var a = ac.GetValueOrDefault(key);
            if (e != a) diffs.Add($"{key}: backup has {e}, restore has {a}");
        }

        Compare(diffs, "account", Accounts(expected), Accounts(actual));
        Compare(diffs, "transaction", Transactions(expected), Transactions(actual));
        Compare(diffs, "bill", expected.Bills.Select(b => Bill(expected, b)), actual.Bills.Select(b => Bill(actual, b)));
        Compare(diffs, "category", expected.Categories.Select(c => CatPath(expected, c.Id) + (c.IsTaxRelated ? " [tax]" : "")),
            actual.Categories.Select(c => CatPath(actual, c.Id) + (c.IsTaxRelated ? " [tax]" : "")));
        Compare(diffs, "tag", (expected.Tags ?? []).Select(t => $"{t.Name}{(t.IsTaxRelated ? " [tax]" : "")}"),
            (actual.Tags ?? []).Select(t => $"{t.Name}{(t.IsTaxRelated ? " [tax]" : "")}"));
        Compare(diffs, "IOU entry", expected.Ious.Entries.Select(e => $"{Person(expected, e.PersonId)}|{e.Date}|{e.Amount}|{e.Description}"),
            actual.Ious.Entries.Select(e => $"{Person(actual, e.PersonId)}|{e.Date}|{e.Amount}|{e.Description}"));
        Compare(diffs, "saved report", expected.Reports.Select(r => $"{r.Name}|{r.Type}"), actual.Reports.Select(r => $"{r.Name}|{r.Type}"));
        return diffs;
    }

    private static void Compare(List<string> diffs, string what, IEnumerable<string> expected, IEnumerable<string> actual)
    {
        var e = expected.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var a = actual.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var missing = e.Where(kv => a.GetValueOrDefault(kv.Key) < kv.Value).Select(kv => kv.Key).ToList();
        var extra = a.Where(kv => e.GetValueOrDefault(kv.Key) < kv.Value).Select(kv => kv.Key).ToList();
        // Name the first few, without amounts or memos, so a report never spills details.
        if (missing.Count > 0) diffs.Add($"{missing.Count} {what}(s) in the backup didn't come back the same");
        if (extra.Count > 0) diffs.Add($"{extra.Count} {what}(s) appeared that aren't in the backup");
    }

    private static string AccountName(BackupSnapshot s, int? id) => id is int i ? s.Accounts.FirstOrDefault(a => a.Id == i)?.Name ?? "?" : "";
    private static string Payee(BackupSnapshot s, int? id) => id is int i ? s.Payees.FirstOrDefault(p => p.Id == i)?.Name ?? "?" : "";
    private static string Person(BackupSnapshot s, int id) => s.Ious.People.FirstOrDefault(p => p.Id == id)?.Name ?? "?";
    private static string CatPath(BackupSnapshot s, int? id)
    {
        if (id is not int i) return "";
        var c = s.Categories.FirstOrDefault(x => x.Id == i);
        if (c is null) return "?";
        return c.ParentId is int p ? $"{CatPath(s, p)}: {c.Name}" : c.Name;
    }
    private static string TagNames(BackupSnapshot s, List<int>? ids) =>
        string.Join(",", (ids ?? []).Select(id => (s.Tags ?? []).FirstOrDefault(t => t.Id == id)?.Name ?? "?").OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

    private static IEnumerable<string> Accounts(BackupSnapshot s) => s.Accounts.Select(a =>
        $"{a.Name}|{a.Type}|{a.OpeningBalance}|{a.AccountNumber}|{a.Notes}|{a.LowBalanceThreshold}|{a.IsActive}|{a.ValueHistory.Count}|{(a.Loan is null ? "" : $"{a.Loan.AnnualRate}/{a.Loan.MonthlyPayment}")}");

    private static IEnumerable<string> Transactions(BackupSnapshot s) => s.Transactions.Select(t =>
        string.Join("|", AccountName(s, t.AccountId), t.Date, t.PostDate, t.Amount, t.Status, t.IsVoided, t.Memo, t.CheckNumber,
            Payee(s, t.PayeeId), CatPath(s, t.CategoryId), AccountName(s, t.TransferAccountId), t.CheckpointReviewed,
            string.Join(";", t.Splits.Select(sp => $"{CatPath(s, sp.CategoryId)}/{sp.Amount}/{sp.Memo}")),
            TagNames(s, t.TagIds),
            t.Imported is null ? "" : $"{t.Imported.Payee}/{t.Imported.Amount}/{t.Imported.Date}/{t.Imported.ExternalId}"));

    private static string Bill(BackupSnapshot s, BBill b) =>
        string.Join("|", b.Name, AccountName(s, b.AccountId), Payee(s, b.PayeeId), CatPath(s, b.CategoryId), AccountName(s, b.TransferAccountId),
            b.Amount, b.FrequencyInterval, b.FrequencyUnit, b.NextDueDate, b.IsActive);
}
