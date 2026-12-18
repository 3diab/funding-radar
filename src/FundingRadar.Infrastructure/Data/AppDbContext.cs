using Microsoft.EntityFrameworkCore;
using FundingRadar.Core.Models;

namespace FundingRadar.Infrastructure.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Opportunity> Opportunities { get; set; }
    public DbSet<OpportunitySupplement> OpportunitySupplements { get; set; }
    public DbSet<CompanyProfile> CompanyProfiles { get; set; }
    public DbSet<FundingSource> FundingSources { get; set; }
    public DbSet<DigestRecipient> DigestRecipients { get; set; }
    public DbSet<DigestDelivery> DigestDeliveries { get; set; }
    public DbSet<ProposalDraft> ProposalDrafts { get; set; }
    public DbSet<CompanyLibraryEntry> CompanyLibraryEntries { get; set; }
    public DbSet<CompanyLibraryFile> CompanyLibraryFiles { get; set; }
    public DbSet<AppUser> AppUsers { get; set; }
    public DbSet<GuestAccount> GuestAccounts { get; set; }
    public DbSet<GuestChallenge> GuestChallenges { get; set; }
    public DbSet<GuestDraft> GuestDrafts { get; set; }
    public DbSet<GuestSupplement> GuestSupplements { get; set; }
    public DbSet<AuditEntry> AuditLogs { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FundingSource>().HasIndex(source => source.Url).IsUnique();
        modelBuilder.Entity<OpportunitySupplement>().HasOne<Opportunity>().WithMany()
            .HasForeignKey(supplement => supplement.OpportunityId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<OpportunitySupplement>().Property(supplement => supplement.Facts).HasColumnType("jsonb");
        modelBuilder.Entity<DigestRecipient>().HasIndex(recipient => recipient.Email).IsUnique();
        var draft = modelBuilder.Entity<ProposalDraft>();
        draft.HasKey(item => item.OpportunityId);
        draft.Property(item => item.OpportunityId).ValueGeneratedNever();
        draft.Property(item => item.ChatLog).HasColumnType("jsonb");
        draft.Property(item => item.CallDetails).HasColumnType("jsonb");
        modelBuilder.Entity<CompanyLibraryFile>().HasOne<CompanyLibraryEntry>().WithMany()
            .HasForeignKey(file => file.EntryId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<AppUser>().HasIndex(user => user.Email).IsUnique();
        modelBuilder.Entity<GuestAccount>().ToTable("GuestAccounts", "guest").HasIndex(user => user.Email).IsUnique();
        var challenge = modelBuilder.Entity<GuestChallenge>().ToTable("GuestChallenges", "guest");
        challenge.HasIndex(item => item.TokenHash).IsUnique();
        challenge.HasIndex(item => new { item.Email, item.CreatedAt });
        challenge.HasIndex(item => new { item.InvitedBy, item.CreatedAt });
        var guestDraft = modelBuilder.Entity<GuestDraft>().ToTable("GuestDrafts", "guest");
        guestDraft.HasKey(item => new { item.GuestId, item.OpportunityId });
        guestDraft.Property(item => item.ChatLog).HasColumnType("jsonb");
        guestDraft.HasOne<GuestAccount>().WithMany().HasForeignKey(item => item.GuestId).OnDelete(DeleteBehavior.Restrict);
        var guestSupplement = modelBuilder.Entity<GuestSupplement>().ToTable("GuestSupplements", "guest");
        guestSupplement.HasIndex(item => new { item.GuestId, item.OpportunityId });
        guestSupplement.Property(item => item.Facts).HasColumnType("jsonb");
        guestSupplement.HasOne<GuestAccount>().WithMany().HasForeignKey(item => item.GuestId).OnDelete(DeleteBehavior.Restrict);
        var delivery = modelBuilder.Entity<DigestDelivery>();
        delivery.HasKey(row => new { row.RecipientId, row.WeekEnd });
        delivery.HasOne<DigestRecipient>().WithMany().HasForeignKey(row => row.RecipientId);
    }
}
