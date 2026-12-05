using System.Threading.Channels;
using EntityFrameworkCore.SqlChangeTracking.SyncEngine.Tests.Infrastructure;
using EntityFrameworkCore.SqlChangeTracking.SyncEngine.Utils;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using static EntityFrameworkCore.SqlChangeTracking.SyncEngine.Utils.SqlDependencyEx;

namespace EntityFrameworkCore.SqlChangeTracking.SyncEngine.Tests;

/// <summary>
/// <see cref="SqlDependencyEx"/>: a table's changes, delivered through Service Broker. It installs a queue, a service
/// and a trigger in the table's database when it starts, and removes them when it stops.
/// <para>
/// Each test signs in as a login that is db_owner and not sysadmin, on a database as a restore leaves it (owned by
/// sa, Service Broker and TRUSTWORTHY off). The setup once also made sa the owner and set TRUSTWORTHY ON, which only
/// a sysadmin can do: such a login then couldn't start after any restore (error 15151).
/// </para>
/// </summary>
public class ServiceBrokerNotificationTests(SqlServerFixture sqlServer)
{
    static readonly TimeSpan NotificationTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Starts_as_db_owner_on_a_restored_database_and_needs_nothing_only_sa_can_set()
    {
        var database = await sqlServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);
        (await database.IsBrokerEnabledAsync()).ShouldBeFalse();

        var listener = await StartListenerAsync(database, _ => { });
        await listener.Stop();

        // It enables Service Broker (db_owner may), without SINGLE_USER, and leaves the rest as it was.
        (await database.IsBrokerEnabledAsync()).ShouldBeTrue();
        (await database.IsTrustworthyAsync()).ShouldBeFalse();
        (await database.OwnerAsync()).ShouldBe("sa");
        (await database.UserAccessAsync()).ShouldBe("MULTI_USER");
    }

    [Fact]
    public async Task Reports_inserts_updates_and_deletes_with_the_rows()
    {
        var database = await sqlServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);
        var notifications = Channel.CreateUnbounded<TableChangedEventArgs>();

        var listener = await StartListenerAsync(database, e => notifications.Writer.TryWrite(e));
        try
        {
            await ExecuteAsAppAsync(database, "INSERT dbo.Items (Name) VALUES ('first')");
            var inserted = await NextAsync(notifications);
            inserted.NotificationType.ShouldBe(NotificationTypes.Insert);
            inserted.Data!.ToString().ShouldContain("first");

            await ExecuteAsAppAsync(database, "UPDATE dbo.Items SET Name = 'second'");
            var updated = await NextAsync(notifications);
            updated.NotificationType.ShouldBe(NotificationTypes.Update);
            updated.Data!.ToString().ShouldContain("second");

            await ExecuteAsAppAsync(database, "DELETE dbo.Items");
            var deleted = await NextAsync(notifications);
            deleted.NotificationType.ShouldBe(NotificationTypes.Delete);
        }
        finally
        {
            await listener.Stop();
        }
    }

    [Fact]
    public async Task Stopping_removes_what_starting_installed()
    {
        var database = await sqlServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);

        var listener = await StartListenerAsync(database, _ => { });
        (await InstalledObjectsAsync(database, listener)).ShouldBe(3);

        await listener.Stop();

        (await InstalledObjectsAsync(database, listener)).ShouldBe(0);
    }

    [Fact]
    public async Task Starts_again_after_a_stop()
    {
        var database = await sqlServer.CreateDatabaseAsync(TestContext.Current.CancellationToken);
        var notifications = Channel.CreateUnbounded<TableChangedEventArgs>();

        var first = await StartListenerAsync(database, _ => { }, identity: "again");
        await first.Stop();

        var second = await StartListenerAsync(database, e => notifications.Writer.TryWrite(e), identity: "again");
        try
        {
            await ExecuteAsAppAsync(database, "INSERT dbo.Items (Name) VALUES ('after restart')");
            (await NextAsync(notifications)).NotificationType.ShouldBe(NotificationTypes.Insert);
        }
        finally
        {
            await second.Stop();
        }
    }

    /// <summary>
    /// Starts listening to dbo.Items as the database's db_owner login. The identity names the installed objects, and
    /// must be unique among listeners running in this process.
    /// </summary>
    static async Task<SqlDependencyEx> StartListenerAsync(TestDatabase database, Action<TableChangedEventArgs> onChange, string? identity = null)
    {
        var listener = new SqlDependencyEx(
            $"{identity ?? "test"}_{database.Name}",
            NullLogger<SqlDependencyEx>.Instance,
            database.AppConnectionString,
            database.Name,
            "Items");

        await listener.Start((_, e, _) =>
        {
            onChange(e);
            return Task.CompletedTask;
        });

        return listener;
    }

    static async Task<TableChangedEventArgs> NextAsync(Channel<TableChangedEventArgs> notifications)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(NotificationTimeout);

        try
        {
            return await notifications.Reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"No notification within {NotificationTimeout.TotalSeconds} s");
        }
    }

    static async Task ExecuteAsAppAsync(TestDatabase database, string sql)
    {
        await using var connection = new SqlConnection(database.AppConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>How many of the listener's queue, service and trigger exist.</summary>
    static Task<int> InstalledObjectsAsync(TestDatabase database, SqlDependencyEx listener) =>
        database.ScalarAsync<int>($"""
            SELECT (SELECT COUNT(*) FROM sys.service_queues WHERE name = '{listener.ConversationQueueName}')
                 + (SELECT COUNT(*) FROM sys.services WHERE name = '{listener.ConversationServiceName}')
                 + (SELECT COUNT(*) FROM sys.triggers WHERE name = '{listener.ConversationTriggerName}')
            """);
}
