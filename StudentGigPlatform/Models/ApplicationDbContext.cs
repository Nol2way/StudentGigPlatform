using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace StudentGigPlatform.Models;

/// <summary>
/// EF Core unit of work. Inherits IdentityDbContext so the Identity tables (AspNetUsers, roles, ...)
/// live in the same database as the gig data, and User is the Identity user type.
/// Only the Services layer should depend on this class.
/// </summary>
public class ApplicationDbContext : IdentityDbContext<User>
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

    // Users are exposed by IdentityDbContext as `Users`.
    public DbSet<Gig> Gigs => Set<Gig>();
    public DbSet<GigApplication> GigApplications => Set<GigApplication>();
    public DbSet<CreditTransaction> CreditTransactions => Set<CreditTransaction>();
    public DbSet<TransactionHistory> TransactionHistories => Set<TransactionHistory>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<GigAttachment> GigAttachments => Set<GigAttachment>();
    public DbSet<GigBookmark> GigBookmarks => Set<GigBookmark>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // Must run first: configures all Identity tables.
        base.OnModelCreating(builder);

        builder.Entity<User>(user =>
        {
            // Last line of defence for the wallet: the database itself rejects a negative balance.
            user.ToTable(t => t.HasCheckConstraint("CK_User_CreditBalance_NonNegative", "CreditBalance >= 0"));

            // The wallet may ONLY be changed by the atomic SQL in GigTransactionService
            // (UPDATE ... SET CreditBalance = CreditBalance + @x), never by saving a User entity.
            // WHY enforce it here? Identity's UserManager.UpdateAsync (change password, add a role,
            // edit the profile...) saves EVERY column of the User object it loaded earlier. If the
            // user was paid between that load and the save, the stale balance would overwrite the
            // new one and credits would silently vanish (a "lost update"). With Ignore, EF leaves
            // the column out of every entity UPDATE, so that cannot happen. INSERT still writes it.
            user.Property(u => u.CreditBalance).Metadata
                .SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);

            // Test Money wallet: identical protection.
            // Precision(18,2): DECIMAL(18,2) in MySQL, so money is exact to the satang.
            user.Property(u => u.TestBalance).HasPrecision(18, 2).Metadata
                .SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);
            user.ToTable(t => t.HasCheckConstraint("CK_User_TestBalance_NonNegative", "TestBalance >= 0"));
        });

        builder.Entity<Gig>(gig =>
        {
            gig.ToTable("Gigs", t =>
            {
                t.HasCheckConstraint("CK_Gig_Reward_Positive", "Reward > 0");
                // null = credits, 0 = Test Money. Nothing else (in particular not the removed Real Money = 1).
                t.HasCheckConstraint("CK_Gig_Currency_Known", "Currency IS NULL OR Currency = 0");
            });

            // Restrict deletes: we never want deleting a user to silently wipe gigs and money history.
            gig.HasOne(g => g.Requester)
               .WithMany(u => u.PostedGigs)
               .HasForeignKey(g => g.RequesterId)
               .OnDelete(DeleteBehavior.Restrict);

            gig.HasOne(g => g.Provider)
               .WithMany(u => u.ProvidedGigs)
               .HasForeignKey(g => g.ProviderId)
               .OnDelete(DeleteBehavior.Restrict);

            gig.HasIndex(g => new { g.Status, g.CreatedAt });
        });

        builder.Entity<GigApplication>(app =>
        {
            app.HasOne(a => a.Gig)
               .WithMany(g => g.Applications)
               .HasForeignKey(a => a.GigId)
               .OnDelete(DeleteBehavior.Cascade);

            app.HasOne(a => a.Applicant)
               .WithMany(u => u.Applications)
               .HasForeignKey(a => a.ApplicantId)
               .OnDelete(DeleteBehavior.Restrict);

            // A student can apply to a given gig only once (enforced even under concurrent requests).
            app.HasIndex(a => new { a.GigId, a.ApplicantId }).IsUnique();
        });

        builder.Entity<CreditTransaction>(tx =>
        {
            tx.ToTable("CreditTransactions");

            tx.HasOne(t => t.User)
              .WithMany(u => u.Transactions)
              .HasForeignKey(t => t.UserId)
              .OnDelete(DeleteBehavior.Restrict);

            tx.HasOne(t => t.Gig)
              .WithMany()
              .HasForeignKey(t => t.GigId)
              .OnDelete(DeleteBehavior.Restrict);

            tx.HasIndex(t => new { t.UserId, t.CreatedAt });
        });

        builder.Entity<TransactionHistory>(tx =>
        {
            // The money ledger only ever holds Test Money (0); the removed Real Money (1) is refused.
            tx.ToTable("TransactionHistories", t => t.HasCheckConstraint("CK_TransactionHistory_Currency_Known", "Currency = 0"));
            tx.Property(t => t.Amount).HasPrecision(18, 2);

            // Restrict: the money ledger is legal/audit history and must outlive gigs and accounts.
            tx.HasOne(t => t.User)
              .WithMany(u => u.WalletTransactions)
              .HasForeignKey(t => t.UserId)
              .OnDelete(DeleteBehavior.Restrict);

            tx.HasOne(t => t.Gig)
              .WithMany()
              .HasForeignKey(t => t.GigId)
              .OnDelete(DeleteBehavior.Restrict);

            // The wallet page lists one user's rows of one currency, newest first.
            tx.HasIndex(t => new { t.UserId, t.Currency, t.CreatedAt });

            // Last line of defence against double spending / double payout, enforced by the DATABASE:
            // a gig can have at most one EscrowHold row and at most one payout row (EscrowRelease OR
            // EscrowRefund, never both, never twice). Even a bug that skipped every status check in C#
            // would fail on INSERT, rolling back the whole transaction. (1/2/3 = WalletTransactionType
            // EscrowHold/Release/Refund.)
            //
            // MySQL has no filtered ("WHERE Type = 1") indexes, so each rule is a STORED generated column
            // that holds the GigId only for the rows the rule is about and NULL otherwise, plus a UNIQUE
            // index on it. A unique index allows any number of NULLs, so only the relevant rows compete.
            // The columns are shadow properties: the C# entity never sees or writes them.
            tx.HasIndex(t => t.GigId, "IX_TransactionHistories_GigId");
            tx.Property<int?>("HoldGigId").HasComputedColumnSql("CASE WHEN `Type` = 1 THEN `GigId` END", stored: true);
            tx.Property<int?>("PayoutGigId").HasComputedColumnSql("CASE WHEN `Type` IN (2, 3) THEN `GigId` END", stored: true);
            tx.HasIndex("HoldGigId").IsUnique().HasDatabaseName("UX_TransactionHistories_OneHoldPerGig");
            tx.HasIndex("PayoutGigId").IsUnique().HasDatabaseName("UX_TransactionHistories_OnePayoutPerGig");
        });

        builder.Entity<ChatMessage>(msg =>
        {
            msg.HasOne(m => m.Gig)
               .WithMany(g => g.Messages)
               .HasForeignKey(m => m.GigId)
               .OnDelete(DeleteBehavior.Cascade);

            msg.HasOne(m => m.Sender)
               .WithMany()
               .HasForeignKey(m => m.SenderId)
               .OnDelete(DeleteBehavior.Restrict);

            msg.HasIndex(m => new { m.GigId, m.SentAt });
        });

        builder.Entity<GigAttachment>(att =>
        {
            // Deleting a gig removes its attachment rows (the files themselves are cleaned up by the service).
            att.HasOne(a => a.Gig)
               .WithMany(g => g.Attachments)
               .HasForeignKey(a => a.GigId)
               .OnDelete(DeleteBehavior.Cascade);

            att.HasOne(a => a.Uploader)
               .WithMany()
               .HasForeignKey(a => a.UploaderId)
               .OnDelete(DeleteBehavior.Restrict);

            att.HasIndex(a => new { a.GigId, a.UploadedAt });
            att.HasIndex(a => a.StoredFileName).IsUnique();
        });

        builder.Entity<GigBookmark>(bm =>
        {
            // Composite key: one bookmark per (user, gig), guaranteed by the database even on a double-click.
            bm.HasKey(b => new { b.UserId, b.GigId });

            // Bookmarks are personal shortcuts, not history: they go away with the gig or the account.
            bm.HasOne(b => b.User)
              .WithMany()
              .HasForeignKey(b => b.UserId)
              .OnDelete(DeleteBehavior.Cascade);

            bm.HasOne(b => b.Gig)
              .WithMany(g => g.Bookmarks)
              .HasForeignKey(b => b.GigId)
              .OnDelete(DeleteBehavior.Cascade);

            bm.HasIndex(b => new { b.UserId, b.CreatedAt });
        });
    }
}
