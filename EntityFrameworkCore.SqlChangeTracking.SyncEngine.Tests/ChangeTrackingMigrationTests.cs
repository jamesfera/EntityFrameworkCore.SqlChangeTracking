using EntityFrameworkCore.SqlChangeTracking.Migrations.Operations;
using EntityFrameworkCore.SqlChangeTracking.SyncEngine.Tests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;

namespace EntityFrameworkCore.SqlChangeTracking.SyncEngine.Tests;

/// <summary>
/// The change tracking migration operations (<see cref="MigrationBuilderExtensions"/>), turned into SQL by
/// <see cref="Migrations.SqlChangeTrackingMigrationsSqlGenerator"/> and run against SQL Server as a db_owner login,
/// as an application's migrations would be.
/// <para>
/// The idempotent forms matter because SQL Server refuses to enable change tracking that's already on: a migration
/// that makes sure of it (on databases where it was set up by hand, and on new ones) must not fail on the first kind.
/// </para>
/// </summary>
public class ChangeTrackingMigrationTests(SqlServerFixture sqlServer)
{
    [Fact]
    public async Task Enabling_for_the_database_sets_the_retention_and_cleanup()
    {
        var database = await sqlServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);

        await MigrateAsync(database, new EnableChangeTrackingForDatabaseOperation(retentionDays: 30, autoCleanup: true));

        (await database.ScalarAsync<string>("""
            SELECT CAST(retention_period AS varchar(10)) + ' ' + retention_period_units_desc + ' ' + CAST(is_auto_cleanup_on AS varchar(1))
            FROM sys.change_tracking_databases WHERE database_id = DB_ID()
            """)).ShouldBe("30 DAYS 1");
    }

    [Fact]
    public async Task Enabling_for_the_database_twice_fails_unless_idempotent()
    {
        var database = await sqlServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);
        await MigrateAsync(database, new EnableChangeTrackingForDatabaseOperation(30, true));

        // SQL Server: "Change tracking is already enabled for database ...".
        (await Should.ThrowAsync<SqlException>(() => MigrateAsync(database, new EnableChangeTrackingForDatabaseOperation(30, true))))
            .Number.ShouldBe(5088);

        await MigrateAsync(database, new EnableChangeTrackingForDatabaseOperation(30, true, idempotent: true));
        (await database.IsChangeTrackingEnabledAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task Idempotent_enable_for_the_database_turns_it_on_when_it_is_off()
    {
        var database = await sqlServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);

        await MigrateAsync(database, new EnableChangeTrackingForDatabaseOperation(30, true, idempotent: true));

        (await database.IsChangeTrackingEnabledAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task Idempotent_disable_for_the_database_runs_whether_it_is_on_or_off()
    {
        var database = await sqlServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);

        await MigrateAsync(database, new DisableChangeTrackingForDatabaseOperation(idempotent: true));
        (await database.IsChangeTrackingEnabledAsync()).ShouldBeFalse();

        await MigrateAsync(database, new EnableChangeTrackingForDatabaseOperation(30, true));
        await MigrateAsync(database, new DisableChangeTrackingForDatabaseOperation(idempotent: true));
        (await database.IsChangeTrackingEnabledAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task Idempotent_table_operations_run_whether_the_table_is_tracked_or_not()
    {
        var database = await sqlServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);
        await MigrateAsync(database, new EnableChangeTrackingForDatabaseOperation(30, true));

        await MigrateAsync(database, new EnableChangeTrackingForTableOperation("Items", idempotent: true));
        await MigrateAsync(database, new EnableChangeTrackingForTableOperation("Items", idempotent: true));
        (await database.IsChangeTrackedAsync("Items")).ShouldBeTrue();

        await MigrateAsync(database, new DisableChangeTrackingForTableOperation("Items", idempotent: true));
        await MigrateAsync(database, new DisableChangeTrackingForTableOperation("Items", idempotent: true));
        (await database.IsChangeTrackedAsync("Items")).ShouldBeFalse();
    }

    [Fact]
    public async Task Snapshot_isolation_can_be_turned_on_when_it_already_is()
    {
        var database = await sqlServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);

        await MigrateAsync(database, new SnapshotIsolationOperation(true));
        await MigrateAsync(database, new SnapshotIsolationOperation(true));

        (await database.ScalarAsync<string>("SELECT snapshot_isolation_state_desc FROM sys.databases WHERE database_id = DB_ID()"))
            .ShouldBe("ON");
    }

    /// <summary>
    /// Generates the operations' SQL with the library's generator and runs it as EF Core runs a migration's commands
    /// (ALTER DATABASE outside a transaction), signed in as the database's db_owner login.
    /// </summary>
    static async Task MigrateAsync(TestDatabase database, params MigrationOperation[] operations)
    {
        var options = new DbContextOptionsBuilder<MigrationContext>()
            .UseSqlServer(database.AppConnectionString, sql => sql.EnableSqlChangeTrackingMigrations())
            .Options;

        await using var context = new MigrationContext(options);

        var commands = context.GetService<IMigrationsSqlGenerator>().Generate(operations, context.Model);

        await context.GetService<IMigrationCommandExecutor>()
            .ExecuteNonQueryAsync(commands, context.GetService<IRelationalConnection>(), TestContext.Current.CancellationToken);
    }

    /// <summary>A context with no entities: only its migration services are used.</summary>
    sealed class MigrationContext(DbContextOptions<MigrationContext> options) : DbContext(options);
}
