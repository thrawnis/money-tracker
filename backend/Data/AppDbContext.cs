using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MoneyTracker.Models;

namespace MoneyTracker.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Institution> Institutions => Set<Institution>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Payee> Payees => Set<Payee>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<TransactionSplit> TransactionSplits => Set<TransactionSplit>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<HiddenSubscription> HiddenSubscriptions => Set<HiddenSubscription>();
    public DbSet<TransactionTag> TransactionTags => Set<TransactionTag>();
    public DbSet<ScheduledTransaction> ScheduledTransactions => Set<ScheduledTransaction>();
    public DbSet<SavedReport> SavedReports => Set<SavedReport>();
    public DbSet<ExportToken> ExportTokens => Set<ExportToken>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<UserPasskeyCredential> PasskeyCredentials => Set<UserPasskeyCredential>();
    public DbSet<UserExternalLogin> ExternalLogins => Set<UserExternalLogin>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<DismissedDuplicateGroup> DismissedDuplicateGroups => Set<DismissedDuplicateGroup>();
    public DbSet<DismissedNameGroup> DismissedNameGroups => Set<DismissedNameGroup>();
    public DbSet<DismissedTransferPair> DismissedTransferPairs => Set<DismissedTransferPair>();
    public DbSet<PayeeMappingRule> PayeeMappingRules => Set<PayeeMappingRule>();
    public DbSet<ImportDraft> ImportDrafts => Set<ImportDraft>();
    public DbSet<SimpleFinConnection> SimpleFinConnections => Set<SimpleFinConnection>();
    public DbSet<SimpleFinAccount> SimpleFinAccounts => Set<SimpleFinAccount>();
    public DbSet<SimpleFinSkippedTransaction> SimpleFinSkippedTransactions => Set<SimpleFinSkippedTransaction>();
    public DbSet<SimpleFinImportedTransaction> SimpleFinImportedTransactions => Set<SimpleFinImportedTransaction>();
    public DbSet<AccountValueSnapshot> AccountValueSnapshots => Set<AccountValueSnapshot>();
    public DbSet<IouPerson> IouPeople => Set<IouPerson>();
    public DbSet<IouEntry> IouEntries => Set<IouEntry>();
    public DbSet<IouPayment> IouPayments => Set<IouPayment>();
    public DbSet<IouAllocation> IouAllocations => Set<IouAllocation>();
    public DbSet<IouShareLink> IouShareLinks => Set<IouShareLink>();
    public DbSet<IouPaidNotice> IouPaidNotices => Set<IouPaidNotice>();
    public DbSet<HoldingSnapshot> HoldingSnapshots => Set<HoldingSnapshot>();
    public DbSet<InvestmentTrade> InvestmentTrades => Set<InvestmentTrade>();
    public DbSet<AccountCheckpoint> AccountCheckpoints => Set<AccountCheckpoint>();
    public DbSet<InvestmentLotPick> InvestmentLotPicks => Set<InvestmentLotPick>();
    public DbSet<Security> Securities => Set<Security>();
    public DbSet<SecurityPrice> SecurityPrices => Set<SecurityPrice>();
    public DbSet<SecurityQuote> SecurityQuotes => Set<SecurityQuote>();
    public DbSet<LoanDetails> LoanDetails => Set<LoanDetails>();
    public DbSet<AiConversation> AiConversations => Set<AiConversation>();
    public DbSet<AiMessage> AiMessages => Set<AiMessage>();
    public DbSet<AiProposal> AiProposals => Set<AiProposal>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<AiConversation>(e =>
        {
            e.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(c => new { c.UserId, c.UpdatedAt });
        });
        modelBuilder.Entity<AiMessage>(e =>
        {
            e.HasOne(m => m.Conversation).WithMany(c => c.Messages).HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.Property(m => m.Role).HasMaxLength(16);
        });
        modelBuilder.Entity<LoanDetails>(e =>
        {
            e.HasOne(l => l.Account).WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(l => l.AccountId).IsUnique();
            e.HasOne(l => l.InterestCategory).WithMany().HasForeignKey(l => l.InterestCategoryId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(l => l.EscrowCategory).WithMany().HasForeignKey(l => l.EscrowCategoryId).OnDelete(DeleteBehavior.SetNull);
            e.Property(l => l.AnnualRate).HasPrecision(7, 4);
        });
        modelBuilder.Entity<Transaction>(e =>
        {
            e.HasOne<Transaction>().WithMany().HasForeignKey(t => t.LoanChargeForTransactionId).OnDelete(DeleteBehavior.Cascade);
            e.Property(t => t.LoanChargeKind).HasMaxLength(16);
            e.Property(t => t.ImportExternalId).HasMaxLength(200);
            e.HasIndex(t => new { t.AccountId, t.ImportExternalId });
        });
        modelBuilder.Entity<IouShareLink>(e =>
        {
            e.HasOne(l => l.Person).WithMany().HasForeignKey(l => l.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.Property(l => l.TokenHash).HasMaxLength(64);
            e.HasIndex(l => l.TokenHash).IsUnique();
            e.HasIndex(l => new { l.UserId, l.PersonId });
        });
        modelBuilder.Entity<IouPaidNotice>(e =>
        {
            e.HasOne(n => n.Person).WithMany().HasForeignKey(n => n.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.Property(n => n.Method).HasMaxLength(32);
            e.HasIndex(n => n.UserId);
        });
        modelBuilder.Entity<AiProposal>(e =>
        {
            e.HasOne(p => p.Message).WithMany(m => m.Proposals).HasForeignKey(p => p.MessageId).OnDelete(DeleteBehavior.Cascade);
            e.Property(p => p.Kind).HasMaxLength(32);
            e.Property(p => p.Status).HasMaxLength(16);
            e.HasIndex(p => p.UserId);
        });

        // ── Per-user ownership ────────────────────────────────────────────────

        modelBuilder.Entity<Account>(e =>
        {
            e.Property(a => a.OpeningBalance).HasPrecision(18, 2);
            e.Property(a => a.LowBalanceThreshold).HasPrecision(18, 2);
            e.HasOne(a => a.User).WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(a => a.Institution).WithMany(i => i.Accounts).HasForeignKey(a => a.InstitutionId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ApplicationUser>(e =>
        {
            e.Property(u => u.LargeTxThreshold).HasPrecision(18, 2);
        });

        modelBuilder.Entity<Institution>(e =>
        {
            e.HasOne(i => i.User).WithMany().HasForeignKey(i => i.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Category>(e =>
        {
            e.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(c => c.Parent).WithMany(c => c.SubCategories).HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Payee>(e =>
        {
            e.HasOne(p => p.User).WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Transaction>(e =>
        {
            e.Property(t => t.Amount).HasPrecision(18, 2);
            e.HasOne(t => t.Payee).WithMany(p => p.Transactions).HasForeignKey(t => t.PayeeId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(t => t.Category).WithMany(c => c.Transactions).HasForeignKey(t => t.CategoryId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(t => t.ScheduledTransaction).WithMany().HasForeignKey(t => t.ScheduledTransactionId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Tag>(e =>
        {
            e.HasOne(t => t.User).WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(t => t.UserId);
        });

        modelBuilder.Entity<HiddenSubscription>(e =>
        {
            e.HasOne(h => h.User).WithMany().HasForeignKey(h => h.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(h => h.Payee).WithMany().HasForeignKey(h => h.PayeeId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(h => new { h.UserId, h.PayeeId }).IsUnique();
        });

        modelBuilder.Entity<TransactionTag>(e =>
        {
            e.HasKey(x => new { x.TransactionId, x.TagId });
            e.HasOne(x => x.Transaction).WithMany(t => t.TransactionTags).HasForeignKey(x => x.TransactionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Tag).WithMany(t => t.TransactionTags).HasForeignKey(x => x.TagId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.TagId);
        });

        modelBuilder.Entity<TransactionSplit>(e =>
        {
            e.Property(s => s.Amount).HasPrecision(18, 2);
            e.HasOne(s => s.Transaction).WithMany(t => t.Splits).HasForeignKey(s => s.TransactionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(s => s.Category).WithMany().HasForeignKey(s => s.CategoryId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ScheduledTransaction>(e =>
        {
            e.Property(s => s.Amount).HasPrecision(18, 2);
            e.HasOne(s => s.User).WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(s => s.Account).WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(s => s.Payee).WithMany().HasForeignKey(s => s.PayeeId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(s => s.Category).WithMany().HasForeignKey(s => s.CategoryId).OnDelete(DeleteBehavior.SetNull);
            // TransferAccountId is a plain FK column with no navigation property — avoids EF ambiguity
            // from having two Account-typed navigations on the same entity
        });

        modelBuilder.Entity<SavedReport>(e =>
        {
            e.HasOne(r => r.User).WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ExportToken>(e =>
        {
            e.HasOne(t => t.User).WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(t => t.Token).IsUnique();
        });

        modelBuilder.Entity<DismissedTransferPair>(e =>
        {
            e.HasOne(d => d.User).WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(d => new { d.UserId, d.TransactionIdA, d.TransactionIdB }).IsUnique();
        });

        modelBuilder.Entity<DismissedNameGroup>(e =>
        {
            e.HasOne(d => d.User).WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(d => new { d.UserId, d.Kind, d.MemberIds }).IsUnique();
        });

        modelBuilder.Entity<DismissedDuplicateGroup>(e =>
        {
            e.Property(d => d.Amount).HasPrecision(18, 2);
            e.HasOne(d => d.User).WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(d => new { d.UserId, d.AccountId, d.Date, d.Amount }).IsUnique();
        });

        modelBuilder.Entity<PayeeMappingRule>(e =>
        {
            e.HasOne(r => r.User).WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(r => r.TargetPayee).WithMany().HasForeignKey(r => r.TargetPayeeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ImportDraft>(e =>
        {
            e.HasOne(d => d.User).WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(d => d.Account).WithMany().HasForeignKey(d => d.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(d => new { d.UserId, d.AccountId }).IsUnique();
            e.HasOne(d => d.SimpleFinAccount).WithMany().HasForeignKey(d => d.SimpleFinAccountId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<SimpleFinConnection>(e =>
        {
            e.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(c => c.UserId).IsUnique(); // one connection per user
        });

        modelBuilder.Entity<SimpleFinAccount>(e =>
        {
            e.Property(a => a.Balance).HasPrecision(18, 2);
            e.HasOne(a => a.Connection).WithMany(c => c.Accounts).HasForeignKey(a => a.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            // Deleting a local account just unlinks it; the SimpleFIN row stays
            // so it can be re-linked elsewhere.
            e.HasOne(a => a.LinkedAccount).WithMany().HasForeignKey(a => a.LinkedAccountId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(a => new { a.ConnectionId, a.ExternalId }).IsUnique();
            // A local account can be the target of at most one bank account,
            // or two feeds would import into it and double every transaction.
            e.HasIndex(a => a.LinkedAccountId).IsUnique().HasFilter("\"LinkedAccountId\" IS NOT NULL");
        });

        modelBuilder.Entity<SimpleFinSkippedTransaction>(e =>
        {
            e.Property(s => s.Amount).HasPrecision(18, 2);
            e.HasOne(s => s.SimpleFinAccount).WithMany(a => a.SkippedTransactions)
                .HasForeignKey(s => s.SimpleFinAccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(s => new { s.SimpleFinAccountId, s.ExternalId }).IsUnique();
        });

        modelBuilder.Entity<SimpleFinImportedTransaction>(e =>
        {
            e.HasOne(i => i.SimpleFinAccount).WithMany()
                .HasForeignKey(i => i.SimpleFinAccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(i => i.Transaction).WithMany()
                .HasForeignKey(i => i.TransactionId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(i => new { i.SimpleFinAccountId, i.ExternalId }).IsUnique();
        });

        // ── IOUs ───────────────────────────────────────────────────────────────
        modelBuilder.Entity<IouPerson>(e =>
        {
            // Removing a user removes their people, and with them every IOU,
            // payment and allocation (all cascade from the person).
            e.HasOne(p => p.User).WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<IouEntry>(e =>
        {
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            // Deleting the purchase keeps the IOU (the debt is still real).
            e.HasOne(x => x.Transaction).WithMany().HasForeignKey(x => x.TransactionId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.UserId, x.PersonId });
            e.HasIndex(x => x.TransactionId);
        });
        modelBuilder.Entity<IouPayment>(e =>
        {
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Transaction).WithMany().HasForeignKey(x => x.TransactionId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.AppliesToEntry).WithMany().HasForeignKey(x => x.AppliesToEntryId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.UserId, x.PersonId });
            e.HasIndex(x => x.TransactionId);
        });
        modelBuilder.Entity<IouAllocation>(e =>
        {
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.HasOne(x => x.Payment).WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Cascade);
            // Derived rows: removed with either their payment or their IOU.
            e.HasOne(x => x.Entry).WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.EntryId);
        });

        modelBuilder.Entity<AccountValueSnapshot>(e =>
        {
            e.Property(v => v.Balance).HasPrecision(18, 2);
            e.HasOne(v => v.Account).WithMany().HasForeignKey(v => v.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(v => new { v.AccountId, v.Date }).IsUnique();
            e.HasIndex(v => v.UserId);
        });

        modelBuilder.Entity<AccountCheckpoint>(e =>
        {
            e.HasOne(c => c.Account).WithMany().HasForeignKey(c => c.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(c => new { c.UserId, c.AccountId, c.Date });
        });
        modelBuilder.Entity<InvestmentTrade>(e =>
        {
            e.HasOne(t => t.Account).WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(t => new { t.UserId, t.AccountId, t.Date });
            e.Property(t => t.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(t => t.Shares).HasPrecision(20, 8);
            e.Property(t => t.Price).HasPrecision(20, 6);
            e.Property(t => t.SplitRatio).HasPrecision(20, 8);
        });
        modelBuilder.Entity<InvestmentLotPick>(e =>
        {
            e.HasOne(p => p.SellTrade).WithMany(t => t.LotPicks).HasForeignKey(p => p.SellTradeId).OnDelete(DeleteBehavior.Cascade);
            // Deleting the purchase drops the pick; that part of the sale then comes from the oldest lots.
            e.HasOne(p => p.LotTrade).WithMany().HasForeignKey(p => p.LotTradeId).OnDelete(DeleteBehavior.Cascade);
            e.Property(p => p.Shares).HasPrecision(20, 8);
        });
        modelBuilder.Entity<Security>(e =>
        {
            e.HasIndex(x => x.Symbol).IsUnique();
            e.Property(x => x.LastPrice).HasPrecision(20, 6);
            e.Property(x => x.PreviousClose).HasPrecision(20, 6);
        });
        modelBuilder.Entity<SecurityQuote>(e =>
        {
            e.HasOne(q => q.Security).WithMany().HasForeignKey(q => q.SecurityId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(q => new { q.SecurityId, q.At }).IsUnique();
            e.HasIndex(q => q.At);
            e.Property(q => q.Price).HasPrecision(20, 6);
        });
        modelBuilder.Entity<SecurityPrice>(e =>
        {
            e.HasOne(p => p.Security).WithMany().HasForeignKey(p => p.SecurityId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(p => new { p.SecurityId, p.Date }).IsUnique();
            e.Property(p => p.Close).HasPrecision(20, 6);
            e.Property(p => p.AdjClose).HasPrecision(20, 6);
        });
        modelBuilder.Entity<HoldingSnapshot>(e =>
        {
            e.Property(h => h.Shares).HasPrecision(24, 8);
            e.Property(h => h.MarketValue).HasPrecision(18, 2);
            e.Property(h => h.CostBasis).HasPrecision(18, 2);
            e.HasOne(h => h.Account).WithMany().HasForeignKey(h => h.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(h => new { h.AccountId, h.Date });
        });

        // ── Auth ──────────────────────────────────────────────────────────────

        modelBuilder.Entity<RefreshToken>(e =>
        {
            e.HasOne(r => r.User).WithMany(u => u.RefreshTokens).HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => r.Token).IsUnique();
        });

        modelBuilder.Entity<UserPasskeyCredential>(e =>
        {
            e.HasOne(c => c.User).WithMany(u => u.PasskeyCredentials).HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserExternalLogin>(e =>
        {
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            // One identity can belong to only one account.
            e.HasIndex(x => new { x.Issuer, x.Subject }).IsUnique();
            e.HasIndex(x => x.UserId);
        });
    }
}
