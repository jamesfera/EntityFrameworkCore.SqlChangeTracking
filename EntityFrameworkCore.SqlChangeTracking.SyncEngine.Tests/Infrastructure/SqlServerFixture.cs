using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace EntityFrameworkCore.SqlChangeTracking.SyncEngine.Tests.Infrastructure;

/// <summary>
/// One SQL Server for the whole test run, in a throwaway container. Each test makes its own database
/// (<see cref="CreateDatabaseAsync"/>), so tests don't share state and can run in parallel.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    /// <summary>SQL Server 2025, as AEX.Inventory's clusters run it.</summary>
    const string SqlServerImage = "mcr.microsoft.com/mssql/server:2025-CU10-ubuntu-24.04";

    readonly MsSqlContainer _sqlServer = new MsSqlBuilder(SqlServerImage).Build();

    public async ValueTask InitializeAsync() => await _sqlServer.StartAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await _sqlServer.DisposeAsync();

    /// <summary>Signs in as sa: for setting up and inspecting databases, not for the code under test.</summary>
    public string AdminConnectionString(string database) =>
        new SqlConnectionStringBuilder(_sqlServer.GetConnectionString())
        {
            InitialCatalog = database,
            TrustServerCertificate = true
        }.ConnectionString;

    /// <summary>
    /// A new database, as a restore leaves one: owned by sa, with Service Broker and TRUSTWORTHY off. Also a login
    /// that is db_owner in it and nothing more (no server role), which is how an application should sign in.
    /// </summary>
    public async Task<TestDatabase> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        var name = "test_" + Guid.NewGuid().ToString("N")[..12];
        var login = name + "_app";
        var password = "Aa1!" + Guid.NewGuid().ToString("N");

        await ExecuteAsync("master", $"""
            CREATE DATABASE [{name}];
            ALTER AUTHORIZATION ON DATABASE::[{name}] TO [sa];
            ALTER DATABASE [{name}] SET DISABLE_BROKER WITH ROLLBACK IMMEDIATE;
            ALTER DATABASE [{name}] SET TRUSTWORTHY OFF;
            CREATE LOGIN [{login}] WITH PASSWORD = '{password}', CHECK_POLICY = ON, CHECK_EXPIRATION = OFF;
            """, cancellationToken);

        await ExecuteAsync(name, $"""
            CREATE USER [{login}] FOR LOGIN [{login}];
            ALTER ROLE db_owner ADD MEMBER [{login}];
            CREATE TABLE dbo.Items (Id int IDENTITY PRIMARY KEY, Name nvarchar(50) NOT NULL);
            """, cancellationToken);

        var appConnectionString = new SqlConnectionStringBuilder(AdminConnectionString(name))
        {
            UserID = login,
            Password = password
        }.ConnectionString;

        return new TestDatabase(this, name, appConnectionString);
    }

    /// <summary>Runs <paramref name="sql"/> as sa.</summary>
    public async Task ExecuteAsync(string database, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(AdminConnectionString(database));
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Runs <paramref name="sql"/> as sa and returns the first column of the first row.</summary>
    public async Task<T> ScalarAsync<T>(string database, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(AdminConnectionString(database));
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T)Convert.ChangeType((await command.ExecuteScalarAsync(cancellationToken))!, typeof(T));
    }
}

/// <param name="AppConnectionString">Signs in as the database's own login: db_owner, not sysadmin.</param>
public sealed record TestDatabase(SqlServerFixture SqlServer, string Name, string AppConnectionString)
{
    public Task<T> ScalarAsync<T>(string sql) => SqlServer.ScalarAsync<T>(Name, sql, TestContext.Current.CancellationToken);

    public Task ExecuteAsync(string sql) => SqlServer.ExecuteAsync(Name, sql, TestContext.Current.CancellationToken);

    public async Task<bool> IsBrokerEnabledAsync() =>
        await ScalarAsync<bool>($"SELECT is_broker_enabled FROM sys.databases WHERE name = '{Name}'");

    public async Task<bool> IsTrustworthyAsync() =>
        await ScalarAsync<bool>($"SELECT is_trustworthy_on FROM sys.databases WHERE name = '{Name}'");

    public async Task<string> OwnerAsync() =>
        await ScalarAsync<string>($"SELECT SUSER_SNAME(owner_sid) FROM sys.databases WHERE name = '{Name}'");

    public async Task<string> UserAccessAsync() =>
        await ScalarAsync<string>($"SELECT user_access_desc FROM sys.databases WHERE name = '{Name}'");

    public async Task<bool> IsChangeTrackingEnabledAsync() =>
        await ScalarAsync<int>("SELECT COUNT(*) FROM sys.change_tracking_databases WHERE database_id = DB_ID()") == 1;

    public async Task<bool> IsChangeTrackedAsync(string table) =>
        await ScalarAsync<int>($"SELECT COUNT(*) FROM sys.change_tracking_tables WHERE object_id = OBJECT_ID('dbo.{table}')") == 1;
}
