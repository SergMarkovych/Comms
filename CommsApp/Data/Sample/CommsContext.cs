using Comms.App.Types;
using Microsoft.EntityFrameworkCore;

namespace Comms.App.Data
{
    public class CommsContext : DbContext
    {
        public CommsContext(DbContextOptions<CommsContext> options) : base(options)
        {
        }

        public DbSet<Sample> Sample { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasDefaultSchema("comms");

            modelBuilder.Entity<Sample>().ToTable("Sample").HasKey(x => x.Id);
            modelBuilder.Entity<Sample>().HasIndex(x => x.Code).IsUnique();
        }
    }
}
