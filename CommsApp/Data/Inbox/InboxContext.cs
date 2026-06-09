using Microsoft.EntityFrameworkCore;

namespace Comms.App.Data.Inbox
{
    public class InboxContext : DbContext
    {
        public InboxContext(DbContextOptions<InboxContext> options) : base(options)
        {
        }

        public DbSet<InboxRow> Messages { get; set; }

        public DbSet<InboxSequenceRow> Sequence { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<InboxRow>(entity =>
            {
                entity.ToTable("InboxMessages");

                // Sequence is the application-assigned monotonic cursor, not a generated identity.
                // ValueGeneratedNever keeps EF from substituting a rowid that would reset on eviction.
                entity.HasKey(x => x.Sequence);
                entity.Property(x => x.Sequence).ValueGeneratedNever();

                entity.Property(x => x.Kind).HasConversion<string>();
            });

            modelBuilder.Entity<InboxSequenceRow>(entity =>
            {
                entity.ToTable("InboxSequence");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Id).ValueGeneratedNever();
            });
        }
    }
}
