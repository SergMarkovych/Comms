using Microsoft.EntityFrameworkCore;

namespace Comms.App.Data.Requests
{
    public class PendingRequestContext : DbContext
    {
        public PendingRequestContext(DbContextOptions<PendingRequestContext> options) : base(options)
        {
        }

        public DbSet<PendingRequestRow> PendingRequests { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<PendingRequestRow>(entity =>
            {
                entity.ToTable("PendingRequests");
                entity.HasKey(x => x.RequestId);
                entity.HasIndex(x => x.Status);
                entity.Property(x => x.Status).HasConversion<string>();
            });
        }
    }
}
