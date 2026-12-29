using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;
using ColdGuard.Infrastructure.Data;

namespace ColdGuard.Infrastructure.Repositories;

public sealed class StockRepository(DbSession db) : RepositoryBase(db), IStockRepository
{
    public Task<long> AddMovementAsync(StockMovement m, CancellationToken ct) =>
        ScalarAsync<long>("""
            INSERT INTO stock_movements (room_id, product_id, quantity, direction, occurred_at, recorded_by, reference, note)
            VALUES (@RoomId, @ProductId, @Quantity, @Direction, @OccurredAt, @RecordedBy, @Reference, @Note)
            RETURNING id
            """, new { m.RoomId, m.ProductId, m.Quantity, Direction = m.Direction.ToString(), m.OccurredAt, m.RecordedBy, m.Reference, m.Note }, ct);

    public Task<IReadOnlyList<StockBalance>> GetBalancesAsync(int roomId, DateTime atUtc, CancellationToken ct) =>
        QueryAsync<StockBalance>("""
            SELECT p.id AS product_id, p.sku, p.name AS product_name, p.unit_of_measure, p.volume_per_unit_m3,
                   SUM(CASE WHEN m.direction = 'In' THEN m.quantity ELSE -m.quantity END) AS quantity
            FROM stock_movements m
            JOIN products p ON p.id = m.product_id
            WHERE m.room_id = @roomId AND m.occurred_at <= @atUtc
            GROUP BY p.id, p.sku, p.name, p.unit_of_measure, p.volume_per_unit_m3
            ORDER BY p.sku
            """, new { roomId, atUtc }, ct);

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<int>>> GetStoredProductIdsAsync(IReadOnlyCollection<int> roomIds, CancellationToken ct)
    {
        if (roomIds.Count == 0) return new Dictionary<int, IReadOnlyList<int>>();
        var rows = await QueryAsync<(int RoomId, int ProductId)>("""
            SELECT room_id, product_id
            FROM stock_movements
            WHERE room_id = ANY(@ids)
            GROUP BY room_id, product_id
            HAVING SUM(CASE WHEN direction = 'In' THEN quantity ELSE -quantity END) > 0
            """, new { ids = roomIds.ToArray() }, ct);
        return rows.GroupBy(r => r.RoomId).ToDictionary(g => g.Key, g => (IReadOnlyList<int>)g.Select(x => x.ProductId).ToList());
    }

    public async Task<PagedResult<MovementView>> ListMovementsAsync(int roomId, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken ct)
    {
        var where = " WHERE m.room_id = @roomId";
        if (fromUtc is not null) where += " AND m.occurred_at >= @fromUtc";
        if (toUtc is not null) where += " AND m.occurred_at < @toUtc";
        var p = new { roomId, fromUtc, toUtc, limit = pageSize, offset = (page - 1) * pageSize };

        var total = await ScalarAsync<long>("SELECT COUNT(*) FROM stock_movements m" + where, p, ct);
        var items = await QueryAsync<MovementView>($"""
            SELECT m.id, m.room_id, m.product_id, pr.sku, pr.name AS product_name, m.quantity, m.direction, m.occurred_at,
                   m.recorded_by, u.display_name AS recorded_by_name, m.reference, m.note
            FROM stock_movements m
            JOIN products pr ON pr.id = m.product_id
            JOIN users u ON u.id = m.recorded_by
            {where}
            ORDER BY m.occurred_at DESC, m.id DESC
            LIMIT @limit OFFSET @offset
            """, p, ct);
        return new PagedResult<MovementView>(items, page, pageSize, total);
    }
}
