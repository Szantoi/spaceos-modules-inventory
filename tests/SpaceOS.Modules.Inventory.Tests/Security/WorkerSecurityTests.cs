using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using SpaceOS.Modules.Inventory.Infrastructure.Migrations;
using Testcontainers.PostgreSql;
using Xunit;

namespace SpaceOS.Modules.Inventory.Tests.Security;

/// <summary>Real PostgreSQL proof for the NOBYPASSRLS inventory worker path.</summary>
public sealed class WorkerSecurityTests : IAsyncLifetime
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine")
        .WithDatabase("inventory_rls")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await using var connection = new NpgsqlConnection(_postgres.GetConnectionString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, """
            CREATE SCHEMA spaceos_inventory;
            CREATE TABLE spaceos_inventory."Reservations" (
                "Id" uuid PRIMARY KEY, "TenantId" uuid NOT NULL, "Status" integer NOT NULL, "ExpiresAt" timestamptz NOT NULL);
            CREATE TABLE spaceos_inventory."ReservationItems" ("Id" uuid PRIMARY KEY, "TenantId" uuid NOT NULL);
            CREATE TABLE spaceos_inventory."InventoryReorderOutboxes" (
                "Id" uuid PRIMARY KEY, "TenantId" uuid NOT NULL, "Payload" text NOT NULL,
                "Status" varchar(20) NOT NULL, "CreatedAt" timestamptz NOT NULL,
                "NextAttemptAt" timestamptz NOT NULL, "LeaseUntil" timestamptz NULL,
                "AttemptCount" integer NOT NULL DEFAULT 0, "LastError" varchar(2000) NULL);
            CREATE ROLE spaceos_inventory_worker LOGIN PASSWORD 'worker-password' NOBYPASSRLS;
            INSERT INTO spaceos_inventory."InventoryReorderOutboxes"
                ("Id", "TenantId", "Payload", "Status", "CreatedAt", "NextAttemptAt", "AttemptCount") VALUES
                ('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa', '11111111-1111-1111-1111-111111111111', '{}', 'Pending', now(), now(), 0),
                ('bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb', '22222222-2222-2222-2222-222222222222', '{}', 'Pending', now(), now(), 0);
            """);
        await ApplyMigrationAsync(connection, new AddWorkerSecurityDefinerProcedures());
    }

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task Worker_is_nobypass_and_can_complete_only_claimed_work_through_routines()
    {
        await using var worker = new NpgsqlConnection(WorkerConnectionString());
        await worker.OpenAsync();

        Assert.False(await ScalarAsync<bool>(worker,
            "SELECT rolbypassrls FROM pg_roles WHERE rolname = 'spaceos_inventory_worker'"));
        await Assert.ThrowsAsync<PostgresException>(() => ScalarAsync<long>(worker,
            "SELECT count(*) FROM spaceos_inventory.\"InventoryReorderOutboxes\""));

        var claimed = await ScalarAsync<long>(worker,
            "SELECT count(*) FROM spaceos_inventory.claim_reorder_outbox_batch(60, 10)");
        Assert.Equal(2L, claimed);
        await ExecuteAsync(worker,
            "SELECT spaceos_inventory.complete_reorder_outbox('aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa')");

        await using var admin = new NpgsqlConnection(_postgres.GetConnectionString());
        await admin.OpenAsync();
        Assert.Equal("Completed", await ScalarAsync<string>(admin,
            "SELECT \"Status\" FROM spaceos_inventory.\"InventoryReorderOutboxes\" WHERE \"TenantId\" = '11111111-1111-1111-1111-111111111111'"));
        Assert.Equal("InFlight", await ScalarAsync<string>(admin,
            "SELECT \"Status\" FROM spaceos_inventory.\"InventoryReorderOutboxes\" WHERE \"TenantId\" = '22222222-2222-2222-2222-222222222222'"));
    }

    private string WorkerConnectionString() => new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString())
    {
        Username = "spaceos_inventory_worker", Password = "worker-password", Pooling = false
    }.ConnectionString;

    private static async Task ApplyMigrationAsync(NpgsqlConnection connection, Migration migration)
    {
        var builder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        migration.GetType().GetMethod("Up", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(migration, [builder]);
        foreach (var operation in builder.Operations.OfType<SqlOperation>())
            await ExecuteAsync(connection, operation.Sql);
    }

    private static async Task<int> ExecuteAsync(NpgsqlConnection connection, string sql)
        => await new NpgsqlCommand(sql, connection).ExecuteNonQueryAsync();

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql)
        => (T)(await new NpgsqlCommand(sql, connection).ExecuteScalarAsync())!;
}
