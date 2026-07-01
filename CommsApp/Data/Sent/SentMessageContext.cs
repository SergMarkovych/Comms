using Microsoft.EntityFrameworkCore;

namespace Comms.App.Data.Sent
{
    public class SentMessageContext : DbContext
    {
        public SentMessageContext(DbContextOptions<SentMessageContext> options) : base(options)
        {
        }

        public DbSet<SentMessageRow> Messages { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<SentMessageRow>(entity =>
            {
                entity.ToTable("SentMessages");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Id).ValueGeneratedNever();
                entity.HasIndex(x => x.ChannelId);
                // AB#758: age-based retention sweeps on SentAt (WHERE SentAt < cutoff).
                entity.HasIndex(x => x.SentAt);
            });
        }
    }
}
