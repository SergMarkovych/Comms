using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;

namespace Comms.App.Data
{
    public static class SqliteSchemaReconciler
    {
        public static void EnsureModelColumns(DbContext context, Type entityClrType, ILogger logger)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(entityClrType);
            ArgumentNullException.ThrowIfNull(logger);

            var entityType = context.Model.FindEntityType(entityClrType);
            if (entityType == null)
            {
                return;
            }

            var storeObject = StoreObjectIdentifier.Create(entityType, StoreObjectType.Table);
            if (storeObject == null)
            {
                return;
            }

            var table = entityType.GetTableName();
            if (string.IsNullOrEmpty(table))
            {
                return;
            }

            // EnsureCreated builds a missing table whole, WITH every model column. So if the table is
            // absent it was either just created complete or will be on this startup pass; either way an
            // ALTER would be wrong. Only a pre-existing table can be missing a later-added column.
            if (!TableExists(context, table))
            {
                return;
            }

            var existingColumns = GetExistingColumns(context, table);

            foreach (var property in entityType.GetProperties())
            {
                var storeObjectValue = storeObject.Value;
                var columnName = property.GetColumnName(storeObjectValue);
                if (string.IsNullOrEmpty(columnName) || existingColumns.Contains(columnName))
                {
                    continue;
                }

                var storeType = ResolveStoreType(property, storeObjectValue);
                if (string.IsNullOrEmpty(storeType))
                {
                    logger.LogError(
                        "Schema reconcile: table {Table} is missing model column {Column}, but its SQLite store type could not be resolved; a real migration is required.",
                        table,
                        columnName);
                    continue;
                }

                if (!property.IsNullable)
                {
                    logger.LogError(
                        "Schema reconcile: table {Table} is missing NON-NULLABLE model column {Column} ({StoreType}); SQLite cannot add a NOT NULL column to a populated table and auto-defaulting would corrupt semantics. A real migration is required.",
                        table,
                        columnName,
                        storeType);
                    continue;
                }

                var ddl = $"ALTER TABLE {Quote(table)} ADD COLUMN {Quote(columnName)} {storeType} NULL";
                context.Database.ExecuteSqlRaw(ddl);

                logger.LogInformation(
                    "Schema reconcile: added missing nullable column {Column} ({StoreType}) to table {Table}.",
                    columnName,
                    storeType,
                    table);
            }
        }

        private static bool TableExists(DbContext context, string table)
        {
            var parameter = new Microsoft.Data.Sqlite.SqliteParameter("$name", table);
            return context.Database
                .SqlQueryRaw<int>(
                    "SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = $name",
                    parameter)
                .AsEnumerable()
                .First() > 0;
        }

        private static HashSet<string> GetExistingColumns(DbContext context, string table)
        {
            // pragma_table_info is read as a table-valued function so the table name binds as a
            // parameter rather than being string-interpolated into PRAGMA syntax.
            var parameter = new Microsoft.Data.Sqlite.SqliteParameter("$name", table);
            var names = context.Database
                .SqlQueryRaw<string>(
                    "SELECT name AS Value FROM pragma_table_info($name)",
                    parameter)
                .AsEnumerable()
                .ToList();

            return new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        }

        private static string ResolveStoreType(IProperty property, StoreObjectIdentifier storeObject) =>
            property.GetColumnType(storeObject)
                ?? property.FindRelationalTypeMapping(storeObject)?.StoreType
                ?? property.FindRelationalTypeMapping()?.StoreType;

        private static string Quote(string identifier) =>
            "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
