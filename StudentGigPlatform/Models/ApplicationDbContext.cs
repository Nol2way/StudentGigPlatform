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
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // Must run first: configures all Identity tables.
        base.OnModelCreating(builder);

        builder.Entity<User>(user =>
        {
            // Last line of defence for the wallet: the database itself rejects a negative balance.
            user.ToTable(t => t.HasCheckConstraint("CK_User_CreditBalance_NonNegative", "CreditBalance >= 0"));
        });

        builder.Entity<Gig>(gig =>
        {
            gig.ToTable("Gigs", t => t.HasCheckConstraint("CK_Gig_Reward_Positive", "Reward > 0"));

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
    }
}
