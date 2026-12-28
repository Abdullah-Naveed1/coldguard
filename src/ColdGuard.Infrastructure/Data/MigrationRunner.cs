using System.Reflection;
using Dapper;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ColdGuard.Infrastructure.Data;

/// <summary>
/// Minimal forward-only migrations: numbered .sql files embedded in this assembly are applied
/// in name order, each in its own transaction, and recorded in schema_migrations.
/// A blocking advisory lock stops two instances migrating at the same time.
/// We use plain SQL (not EF migrations) because the whole data layer is hand-written SQL with Dapper.
/// </summary>
public sealed class MigrationRunner(NpgsqlDataSource dataSource, ILogger<MigrationRunner> logger)
{
    private const long LockKey = 0x_C01D_6A2D;

    public async Task<int> MigrateAsync(CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync("SELECT pg_advisory_lock(@k)", new { k = LockKey });
        try
        {
            await connection.ExecuteAsync("""
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version     TEXT PRIMARY KEY,
                    applied_at  TIMESTAMPTZ NOT NULL DEFAULT now()
                )
                """);
            var applied = (await connection.QueryAsync<string>("SELECT version FROM schema_migrations")).ToHashSet();

            var assembly = typeof(MigrationRunner).Assembly;
            var scripts = assembly.GetManifestResourceNames()
                .Where(n => n.Contains(".Migrations.") && n.EndsWith(".sql", StringComparison.Ordinal))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

            var count = 0;
            foreach (var resource in scripts)
            {
                var version = VersionOf(resource);
                if (applied.Contains(version)) continue;

                var sql = await ReadAsync(assembly, resource);
                await using var tx = await connection.BeginTransactionAsync(ct);
                await connection.ExecuteAsync(new CommandDefinition(sql, transaction: tx, cancellationToken: ct));
                await connection.ExecuteAsync(new CommandDefinition(
                    "INSERT INTO schema_migrations(version) VALUES (@version)", new { version }, tx, cancellationToken: ct));
                await tx.CommitAsync(ct);
                logger.LogInformation("Applied migration {Version}", version);
                count++;
            }
            return count;
        }
        finally
        {
            await connection.ExecuteAsync("SELECT pg_advisory_unlock(@k)", new { k = LockKey });
        }
    }

    // "ColdGuard.Infrastructure.Data.Migrations.0001_schema.sql" -> "0001_schema"
    private static string VersionOf(string resource)
    {
        var withoutExt = resource[..^4];
        return withoutExt[(withoutExt.LastIndexOf(".Migrations.", StringComparison.Ordinal) + ".Migrations.".Length)..];
    }

    private static async Task<string> ReadAsync(Assembly assembly, string resource)
    {
        await using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
