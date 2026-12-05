using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace EntityFrameworkCore.SqlChangeTracking.Migrations.Operations
{
    public class DisableChangeTrackingForDatabaseOperation : MigrationOperation
    {
        /// <summary>
        /// When true, the generated SQL only disables change tracking if it is currently enabled for the database.
        /// </summary>
        public bool Idempotent { get; }

        public DisableChangeTrackingForDatabaseOperation(bool idempotent = false)
        {
            Idempotent = idempotent;
        }
    }
}
