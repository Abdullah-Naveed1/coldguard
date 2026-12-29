using System.Data;
using ColdGuard.Application.Abstractions;
using Dapper;
using Npgsql;

namespace ColdGuard.Infrastructure.Data;

/// <summary>
/// One database connection (and at most one transaction) per HTTP request or per background cycle.
/// Registered as scoped. Repositories ask it for the connection, so everything inside
/// <see cref="BeginAsync"/> … Commit runs in the same transaction without passing it around.
/// </summary>
public sealed class DbSession(NpgsqlDataSource dataSource) : IUnitOfWork, IAsyncDisposable
{
    private NpgsqlConnection? _connection;
    private NpgsqlTransaction? _transaction;

    public IDbTransaction? Transaction => _transaction;

    public async Task<NpgsqlConnection> ConnectionAsync(CancellationToken ct)
    {
        if (_connection is null)
            _connection = await dataSource.OpenConnectionAsync(ct);
        return _connection;
    }

    public async Task<ITransaction> BeginAsync(CancellationToken ct = default)
    {
        // Nested call: join the outer transaction; only the outermost commit counts.
        if (_transaction is not null) return new JoinedTransaction();

        var connection = await ConnectionAsync(ct);
        _transaction = await connection.BeginTransactionAsync(ct);
        return new OwnedTransaction(this);
    }

    public CommandDefinition Command(string sql, object? parameters, CancellationToken ct) =>
        new(sql, parameters, _transaction, cancellationToken: ct);

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null) await _transaction.DisposeAsync();
        if (_connection is not null) await _connection.DisposeAsync();
    }

    private sealed class OwnedTransaction(DbSession session) : ITransaction
    {
        private bool _done;

        public async Task CommitAsync(CancellationToken ct = default)
        {
            await session._transaction!.CommitAsync(ct);
            await EndAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_done) return;
            try { await session._transaction!.RollbackAsync(); }
            finally { await EndAsync(); }
        }

        private async Task EndAsync()
        {
            _done = true;
            if (session._transaction is not null) await session._transaction.DisposeAsync();
            session._transaction = null;
        }
    }

    private sealed class JoinedTransaction : ITransaction
    {
        public Task CommitAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>Base class with the two Dapper calls every repository needs.</summary>
public abstract class RepositoryBase(DbSession db)
{
    protected DbSession Db => db;

    protected async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? p, CancellationToken ct)
    {
        var c = await db.ConnectionAsync(ct);
        return (await c.QueryAsync<T>(db.Command(sql, p, ct))).AsList();
    }

    protected async Task<T?> QuerySingleOrDefaultAsync<T>(string sql, object? p, CancellationToken ct)
    {
        var c = await db.ConnectionAsync(ct);
        return await c.QuerySingleOrDefaultAsync<T>(db.Command(sql, p, ct));
    }

    protected async Task<T> ScalarAsync<T>(string sql, object? p, CancellationToken ct)
    {
        var c = await db.ConnectionAsync(ct);
        return (await c.ExecuteScalarAsync<T>(db.Command(sql, p, ct)))!;
    }

    protected async Task<int> ExecuteAsync(string sql, object? p, CancellationToken ct)
    {
        var c = await db.ConnectionAsync(ct);
        return await c.ExecuteAsync(db.Command(sql, p, ct));
    }
}

/// <summary>PostgreSQL session-level advisory lock on its own connection.</summary>
public sealed class PostgresAdvisoryLock(NpgsqlDataSource dataSource) : IDistributedLock
{
    public async Task<IAsyncDisposable?> TryAcquireAsync(string name, CancellationToken ct = default)
    {
        var connection = await dataSource.OpenConnectionAsync(ct);
        var acquired = await connection.ExecuteScalarAsync<bool>(
            new CommandDefinition("SELECT pg_try_advisory_lock(hashtext(@name))", new { name }, cancellationToken: ct));
        if (acquired) return new Handle(connection, name);
        await connection.DisposeAsync();
        return null;
    }

    private sealed class Handle(NpgsqlConnection connection, string name) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await connection.ExecuteAsync("SELECT pg_advisory_unlock(hashtext(@name))", new { name }); }
            finally { await connection.DisposeAsync(); }   // closing the connection releases it anyway
        }
    }
}
