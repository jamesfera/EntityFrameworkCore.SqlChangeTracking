using EntityFrameworkCore.SqlChangeTracking.SyncEngine.Tests.Infrastructure;

// One SQL Server for the whole run, which the test classes take in their constructors. Each test makes its own
// database, so they can run in parallel.
[assembly: AssemblyFixture(typeof(SqlServerFixture))]
