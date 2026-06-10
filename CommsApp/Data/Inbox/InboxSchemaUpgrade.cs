using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Comms.App.Data.Inbox
{
    public static class InboxSchemaUpgrade
    {
        public static void EnsureMessageThreadIdColumn(DatabaseFacade database)
        {
            ArgumentNullException.ThrowIfNull(database);

            // EnsureCreated only creates a missing table whole; it never adds a column to an existing
            // table, so a DB created before MessageThreadId was added needs this additive backfill.
            var tableExists = database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = 'InboxMessages'")
                .AsEnumerable()
                .First();

            if (tableExists == 0)
            {
                return;
            }

            var columnExists = database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_table_info('InboxMessages') WHERE name = 'MessageThreadId'")
                .AsEnumerable()
                .First();

            if (columnExists == 0)
            {
                database.ExecuteSqlRaw("ALTER TABLE InboxMessages ADD COLUMN MessageThreadId INTEGER NULL");
            }
        }
    }
}
