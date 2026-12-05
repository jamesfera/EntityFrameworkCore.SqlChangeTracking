using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace EntityFrameworkCore.SqlChangeTracking.Migrations.Operations
{
    public class EnableChangeTrackingForDatabaseOperation : MigrationOperation
    {
        public int RetentionDays { get; }
        public bool AutoCleanup { get; }

        /// <summary>
        /// When true, the generated SQL only enables change tracking if it is not already enabled for the database
        /// (SQL Server refuses to enable it twice).
        /// </summary>
        public bool Idempotent { get; }

        public EnableChangeTrackingForDatabaseOperation(int retentionDays = 2, bool autoCleanup = true, bool idempotent = false)
        {
            RetentionDays = retentionDays;
            AutoCleanup = autoCleanup;
            Idempotent = idempotent;
        }
    }
}
