using Microsoft.EntityFrameworkCore;
using FundingRadar.Core.Models;

namespace FundingRadar.Infrastructure.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Opportunity> Opportunities { get; set; }
    public DbSet<CompanyProfile> CompanyProfiles { get; set; }
    public DbSet<FundingSource> FundingSources { get; set; }
    public DbSet<DigestRecipient> DigestRecipients { get; set; }
    public DbSet<DigestDelivery> DigestDeliveries { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FundingSource>().HasIndex(source => source.Url).IsUnique();
        modelBuilder.Entity<DigestRecipient>().HasIndex(recipient => recipient.Email).IsUnique();
        var delivery = modelBuilder.Entity<DigestDelivery>();
        delivery.HasKey(row => new { row.RecipientId, row.WeekEnd });
        delivery.HasOne<DigestRecipient>().WithMany().HasForeignKey(row => row.RecipientId);
    }
}
