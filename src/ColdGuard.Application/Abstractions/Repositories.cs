using ColdGuard.Application.Contracts;
using ColdGuard.Domain;

namespace ColdGuard.Application.Abstractions;

// Repository interfaces. The application depends only on these; the Dapper classes in
// ColdGuard.Infrastructure implement them. Read models (…View) are returned where a join is
// always needed, so the service layer never builds SQL.

/// <summary>Row-level restriction applied to list queries. Null members mean "no restriction".</summary>
public sealed record ScopeFilter(int? RegionId, IReadOnlyCollection<int>? RoomIds)
{
    public static readonly ScopeFilter None = new(null, null);
}

public interface IUserRepository
{
    Task<User?> GetByUsernameAsync(string username, CancellationToken ct);
    Task<User?> GetAsync(int id, CancellationToken ct);
    Task<IReadOnlyList<User>> ListAsync(CancellationToken ct);
    Task<int> CreateAsync(User user, CancellationToken ct);
    Task UpdateAsync(User user, CancellationToken ct);
    Task<IReadOnlyList<int>> GetAssignedRoomIdsAsync(int userId, CancellationToken ct);
    Task SetAssignedRoomsAsync(int userId, IReadOnlyCollection<int> roomIds, CancellationToken ct);
}

public interface IRegionRepository
{
    Task<IReadOnlyList<Region>> ListAsync(CancellationToken ct);
    Task<Region?> GetAsync(int id, CancellationToken ct);
    Task<int> CreateAsync(string name, CancellationToken ct);
}

public interface ILocationRepository
{
    Task<IReadOnlyList<LocationView>> ListAsync(ScopeFilter scope, bool includeInactive, CancellationToken ct);
    Task<LocationView?> GetAsync(int id, CancellationToken ct);
    Task<IReadOnlyList<Location>> ListActiveAsync(CancellationToken ct);
    Task<int> CreateAsync(Location location, CancellationToken ct);
    Task UpdateAsync(Location location, CancellationToken ct);
    Task<bool> HasRoomsAsync(int locationId, CancellationToken ct);
    Task RecordFetchSuccessAsync(int locationId, DateTime atUtc, CancellationToken ct);
    Task RecordFetchFailureAsync(int locationId, DateTime atUtc, string error, CancellationToken ct);
    Task<IReadOnlyDictionary<int, LocationFetchStatus>> GetFetchStatusesAsync(CancellationToken ct);
}

public interface IRoomRepository
{
    Task<IReadOnlyList<RoomView>> ListAsync(ScopeFilter scope, int? locationId, RoomStatus? status, CancellationToken ct);
    Task<RoomView?> GetAsync(int id, CancellationToken ct);
    Task<int> CreateAsync(StorageRoom room, CancellationToken ct);
    Task UpdateAsync(StorageRoom room, CancellationToken ct);
    /// <summary>SELECT … FOR UPDATE: serialises concurrent stock movements on the same room.</summary>
    Task LockAsync(int roomId, CancellationToken ct);
    Task<bool> CodeExistsAsync(string code, int? exceptId, CancellationToken ct);
}

public interface IRequirementRepository
{
    Task<IReadOnlyList<RoomRequirement>> ListForRoomAsync(int roomId, CancellationToken ct);
    Task<RoomRequirement?> GetInForceAsync(int roomId, DateTime atUtc, CancellationToken ct);
    Task<IReadOnlyDictionary<int, RoomRequirement>> GetInForceForRoomsAsync(IReadOnlyCollection<int> roomIds, DateTime atUtc, CancellationToken ct);
    Task<RoomRequirement?> GetAsync(int id, CancellationToken ct);
    Task<int> AddAsync(RoomRequirement requirement, CancellationToken ct);
}

public interface IProductRepository
{
    Task<IReadOnlyList<Product>> ListAsync(bool includeInactive, CancellationToken ct);
    Task<Product?> GetAsync(int id, CancellationToken ct);
    Task<IReadOnlyList<Product>> GetManyAsync(IReadOnlyCollection<int> ids, CancellationToken ct);
    Task<bool> SkuExistsAsync(string sku, int? exceptId, CancellationToken ct);
    Task<int> CreateAsync(Product product, CancellationToken ct);
    Task UpdateAsync(Product product, CancellationToken ct);
}

public interface IStockRepository
{
    Task<long> AddMovementAsync(StockMovement movement, CancellationToken ct);
    /// <summary>Stock per product in a room at a moment, derived by summing movements up to it.</summary>
    Task<IReadOnlyList<StockBalance>> GetBalancesAsync(int roomId, DateTime atUtc, CancellationToken ct);
    /// <summary>Products with a positive balance, per room - used by the rule engine.</summary>
    Task<IReadOnlyDictionary<int, IReadOnlyList<int>>> GetStoredProductIdsAsync(IReadOnlyCollection<int> roomIds, CancellationToken ct);
    Task<PagedResult<MovementView>> ListMovementsAsync(int roomId, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken ct);
}

public interface IWeatherRepository
{
    Task<int> InsertAsync(IReadOnlyList<WeatherReading> readings, CancellationToken ct);
    Task<IReadOnlyDictionary<int, WeatherReading>> GetLatestObservationsAsync(IReadOnlyCollection<int> locationIds, CancellationToken ct);
    /// <summary>The newest forecast fetch per location, limited to hours after <paramref name="fromUtc"/>.</summary>
    Task<IReadOnlyDictionary<int, IReadOnlyList<WeatherReading>>> GetLatestForecastsAsync(IReadOnlyCollection<int> locationIds, DateTime fromUtc, CancellationToken ct);
    Task<PagedResult<WeatherReading>> ListAsync(int locationId, ReadingKind? kind, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken ct);
    Task<WeatherReading?> GetAsync(long id, CancellationToken ct);
    /// <summary>Deletes old forecast rows that no alert refers to. Returns rows deleted.</summary>
    Task<int> PruneForecastsAsync(DateTime olderThanUtc, CancellationToken ct);
}

public interface IAlertRuleRepository
{
    Task<IReadOnlyList<AlertRule>> ListAsync(CancellationToken ct);
    Task<AlertRule?> GetAsync(int id, CancellationToken ct);
    Task UpdateAsync(AlertRule rule, CancellationToken ct);
}

public interface IAlertRepository
{
    Task<PagedResult<AlertView>> ListAsync(AlertQuery query, ScopeFilter scope, CancellationToken ct);
    Task<AlertView?> GetViewAsync(long id, CancellationToken ct);
    Task<Alert?> GetAsync(long id, CancellationToken ct);
    /// <summary>SELECT … FOR UPDATE inside the current transaction, so a user acknowledging and the
    /// rule engine updating the same alert cannot overwrite each other.</summary>
    Task<Alert?> GetForUpdateAsync(long id, CancellationToken ct);
    /// <summary>Unresolved alerts of a location, locked FOR UPDATE for the rest of the transaction.</summary>
    Task<IReadOnlyList<Alert>> GetUnresolvedForLocationAsync(int locationId, CancellationToken ct);
    Task<IReadOnlyList<Alert>> GetRecentlyResolvedForLocationAsync(int locationId, DateTime sinceUtc, CancellationToken ct);
    Task<long> InsertAsync(Alert alert, CancellationToken ct);
    Task UpdateAsync(Alert alert, CancellationToken ct);
    Task<long> AddEventAsync(AlertEvent alertEvent, CancellationToken ct);
    Task<IReadOnlyList<AlertEvent>> ListEventsAsync(long alertId, CancellationToken ct);
    Task<IReadOnlyList<AlertEventView>> FeedAsync(long afterId, int limit, ScopeFilter scope, CancellationToken ct);
    Task AddAcknowledgementAsync(AlertAcknowledgement ack, CancellationToken ct);
    Task<IReadOnlyList<AcknowledgementView>> ListAcknowledgementsAsync(long alertId, CancellationToken ct);
    Task<IReadOnlyList<ForecastOutcome>> ForecastOutcomesAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct);
}

public interface IWebhookRepository
{
    Task<IReadOnlyList<WebhookSubscription>> ListAsync(CancellationToken ct);
    Task<WebhookSubscription?> GetAsync(int id, CancellationToken ct);
    Task<int> CreateAsync(WebhookSubscription subscription, CancellationToken ct);
    Task UpdateAsync(WebhookSubscription subscription, CancellationToken ct);
    /// <summary>Creates one pending delivery per (active subscription, new alert event). Idempotent.</summary>
    Task<int> EnqueueNewEventsAsync(CancellationToken ct);
    Task<IReadOnlyList<PendingDelivery>> GetDueDeliveriesAsync(DateTime nowUtc, int limit, CancellationToken ct);
    Task MarkDeliveredAsync(long deliveryId, int statusCode, DateTime atUtc, CancellationToken ct);
    Task MarkAttemptFailedAsync(long deliveryId, int? statusCode, string error, DateTime? nextAttemptUtc, CancellationToken ct);
    Task<IReadOnlyList<DeliveryView>> ListDeliveriesAsync(int subscriptionId, int limit, CancellationToken ct);
}
