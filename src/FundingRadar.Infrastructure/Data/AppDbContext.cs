using Microsoft.EntityFrameworkCore;
using FundingRadar.Core.Models;

namespace FundingRadar.Infrastructure.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Opportunity> Opportunities { get; set; }
    public DbSet<CompanyProfile> CompanyProfiles { get; set; }
    public DbSet<FundingSource> FundingSources { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<FundingSource>().HasIndex(source => source.Url).IsUnique();
}
