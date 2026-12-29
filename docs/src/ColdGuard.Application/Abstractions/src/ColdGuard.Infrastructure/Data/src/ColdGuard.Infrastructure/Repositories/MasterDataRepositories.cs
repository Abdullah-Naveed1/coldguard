using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;
using ColdGuard.Infrastructure.Data;

namespace ColdGuard.Infrastructure.Repositories;

// Enums are always written as strings (e.g. role.ToString()) to match the TEXT + CHECK columns;
// Dapper parses them back into enums when reading.

public sealed class UserRepository(DbSession db) : RepositoryBase(db), IUserRepository
{
    private const string Columns = "id, username, display_name, password_hash, role, region_id, is_active, created_at";

    public Task<User?> GetByUsernameAsync(string username, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<User>($"SELECT {Columns} FROM users WHERE username = @username", new { username }, ct);

    public Task<User?> GetAsync(int id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<User>($"SELECT {Columns} FROM users WHERE id = @id", new { id }, ct);

    public Task<IReadOnlyList<User>> ListAsync(CancellationToken ct) =>
        QueryAsync<User>($"SELECT {Columns} FROM users ORDER BY username", null, ct);

    public Task<int> CreateAsync(User u, CancellationToken ct) =>
        ScalarAsync<int>("""
            INSERT INTO users (username, display_name, password_hash, role, region_id, is_active, created_at)
            VALUES (@Username, @DisplayName, @PasswordHash, @Role, @RegionId, @IsActive, @CreatedAt)
            RETURNING id
            """, new { u.Username, u.DisplayName, u.PasswordHash, Role = u.Role.ToString(), u.RegionId, u.IsActive, u.CreatedAt }, ct);

    public Task UpdateAsync(User u, CancellationToken ct) =>
        ExecuteAsync("""
            UPDATE users SET display_name = @DisplayName, role = @Role, region_id = @RegionId, is_active = @IsActive
            WHERE id = @Id
            """, new { u.Id, u.DisplayName, Role = u.Role.ToString(), u.RegionId, u.IsActive }, ct);

    public Task<IReadOnlyList<int>> GetAssignedRoomIdsAsync(int userId, CancellationToken ct) =>
        QueryAsync<int>("SELECT room_id FROM room_operator_assignments WHERE user_id = @userId ORDER BY room_id", new { userId }, ct);

    public async Task SetAssignedRoomsAsync(int userId, IReadOnlyCollection<int> roomIds, CancellationToken ct)
    {
        await ExecuteAsync("DELETE FROM room_operator_assignments WHERE user_id = @userId", new { userId }, ct);
        if (roomIds.Count > 0)
            await ExecuteAsync("""
                INSERT INTO room_operator_assignments (user_id, room_id)
                SELECT @userId, unnest(@roomIds)
                """, new { userId, roomIds = roomIds.ToArray() }, ct);
    }
}

public sealed class RegionRepository(DbSession db) : RepositoryBase(db), IRegionRepository
{
    public Task<IReadOnlyList<Region>> ListAsync(CancellationToken ct) =>
        QueryAsync<Region>("SELECT id, name FROM regions ORDER BY name", null, ct);

    public Task<Region?> GetAsync(int id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<Region>("SELECT id, name FROM regions WHERE id = @id", new { id }, ct);

    public Task<int> CreateAsync(string name, CancellationToken ct) =>
        ScalarAsync<int>("INSERT INTO regions (name) VALUES (@name) RETURNING id", new { name }, ct);
}

public sealed class LocationRepository(DbSession db) : RepositoryBase(db), ILocationRepository
{
    private const string ViewSql = """
        SELECT l.id, l.region_id, g.name AS region_name, l.name, l.country_code, l.latitude, l.longitude,
               l.time_zone, l.provider_key, l.is_active,
               s.last_success_at, s.last_attempt_at, COALESCE(s.consecutive_failures, 0) AS consecutive_failures, s.last_error
        FROM locations l
        JOIN regions g ON g.id = l.region_id
        LEFT JOIN location_fetch_status s ON s.location_id = l.id
        """;

    public Task<IReadOnlyList<LocationView>> ListAsync(ScopeFilter scope, bool includeInactive, CancellationToken ct)
    {
        var sql = ViewSql + " WHERE 1 = 1";
        if (!includeInactive) sql += " AND l.is_active";
        if (scope.RegionId is not null) sql += " AND l.region_id = @RegionId";
        if (scope.RoomIds is not null) sql += " AND l.id IN (SELECT location_id FROM storage_rooms WHERE id = ANY(@RoomIds))";
        return QueryAsync<LocationView>(sql + " ORDER BY l.name", new { scope.RegionId, RoomIds = scope.RoomIds?.ToArray() }, ct);
    }

    public Task<LocationView?> GetAsync(int id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<LocationView>(ViewSql + " WHERE l.id = @id", new { id }, ct);

    public Task<IReadOnlyList<Location>> ListActiveAsync(CancellationToken ct) =>
        QueryAsync<Location>("""
            SELECT id, region_id, name, country_code, latitude, longitude, time_zone, provider_key, is_active, created_at
            FROM locations WHERE is_active ORDER BY id
            """, null, ct);

    public Task<int> CreateAsync(Location l, CancellationToken ct) =>
        ScalarAsync<int>("""
            INSERT INTO locations (region_id, name, country_code, latitude, longitude, time_zone, provider_key, is_active)
            VALUES (@RegionId, @Name, @CountryCode, @Latitude, @Longitude, @TimeZone, @ProviderKey, @IsActive)
            RETURNING id
            """, l, ct);

    public Task UpdateAsync(Location l, CancellationToken ct) =>
        ExecuteAsync("""
            UPDATE locations SET region_id = @RegionId, name = @Name, country_code = @CountryCode, latitude = @Latitude,
                   longitude = @Longitude, time_zone = @TimeZone, provider_key = @ProviderKey, is_active = @IsActive
            WHERE id = @Id
            """, l, ct);

    public async Task<bool> HasRoomsAsync(int locationId, CancellationToken ct) =>
        await ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM storage_rooms WHERE location_id = @locationId)", new { locationId }, ct);

    public Task RecordFetchSuccessAsync(int locationId, DateTime atUtc, CancellationToken ct) =>
        ExecuteAsync("""
            INSERT INTO location_fetch_status (location_id, last_attempt_at, last_success_at, consecutive_failures, last_error)
            VALUES (@locationId, @atUtc, @atUtc, 0, NULL)
            ON CONFLICT (location_id) DO UPDATE
              SET last_attempt_at = EXCLUDED.last_attempt_at, last_success_at = EXCLUDED.last_success_at,
                  consecutive_failures = 0, last_error = NULL
            """, new { locationId, atUtc }, ct);

    public Task RecordFetchFailureAsync(int locationId, DateTime atUtc, string error, CancellationToken ct) =>
        ExecuteAsync("""
            INSERT INTO location_fetch_status (location_id, last_attempt_at, consecutive_failures, last_error)
            VALUES (@locationId, @atUtc, 1, @error)
            ON CONFLICT (location_id) DO UPDATE
              SET last_attempt_at = EXCLUDED.last_attempt_at,
                  consecutive_failures = location_fetch_status.consecutive_failures + 1,
                  last_error = EXCLUDED.last_error
            """, new { locationId, atUtc, error }, ct);

    public async Task<IReadOnlyDictionary<int, LocationFetchStatus>> GetFetchStatusesAsync(CancellationToken ct) =>
        (await QueryAsync<LocationFetchStatus>(
            "SELECT location_id, last_attempt_at, last_success_at, consecutive_failures, last_error FROM location_fetch_status", null, ct))
        .ToDictionary(s => s.LocationId);
}

public sealed class RoomRepository(DbSession db) : RepositoryBase(db), IRoomRepository
{
    private const string ViewSql = """
        SELECT r.id, r.code, r.name, r.location_id, l.name AS location_name, l.time_zone, l.region_id,
               r.capacity_m3, r.status, r.heat_buffer_c, r.cold_buffer_c, r.humidity_buffer_pct, r.created_at, r.updated_at
        FROM storage_rooms r
        JOIN locations l ON l.id = r.location_id
        """;

    public Task<IReadOnlyList<RoomView>> ListAsync(ScopeFilter scope, int? locationId, RoomStatus? status, CancellationToken ct)
    {
        var sql = ViewSql + " WHERE 1 = 1";
        if (scope.RegionId is not null) sql += " AND l.region_id = @RegionId";
        if (scope.RoomIds is not null) sql += " AND r.id = ANY(@RoomIds)";
        if (locationId is not null) sql += " AND r.location_id = @locationId";
        if (status is not null) sql += " AND r.status = @status";
        return QueryAsync<RoomView>(sql + " ORDER BY r.code",
            new { scope.RegionId, RoomIds = scope.RoomIds?.ToArray(), locationId, status = status?.ToString() }, ct);
    }

    public Task<RoomView?> GetAsync(int id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<RoomView>(ViewSql + " WHERE r.id = @id", new { id }, ct);

    public Task<int> CreateAsync(StorageRoom r, CancellationToken ct) =>
        ScalarAsync<int>("""
            INSERT INTO storage_rooms (location_id, code, name, capacity_m3, status, heat_buffer_c, cold_buffer_c, humidity_buffer_pct, created_at, updated_at)
            VALUES (@LocationId, @Code, @Name, @CapacityM3, @Status, @HeatBufferC, @ColdBufferC, @HumidityBufferPct, @CreatedAt, @UpdatedAt)
            RETURNING id
            """, new { r.LocationId, r.Code, r.Name, r.CapacityM3, Status = r.Status.ToString(), r.HeatBufferC, r.ColdBufferC, r.HumidityBufferPct, r.CreatedAt, r.UpdatedAt }, ct);

    public Task UpdateAsync(StorageRoom r, CancellationToken ct) =>
        ExecuteAsync("""
            UPDATE storage_rooms SET name = @Name, capacity_m3 = @CapacityM3, status = @Status, heat_buffer_c = @HeatBufferC,
                   cold_buffer_c = @ColdBufferC, humidity_buffer_pct = @HumidityBufferPct, updated_at = @UpdatedAt
            WHERE id = @Id
            """, new { r.Id, r.Name, r.CapacityM3, Status = r.Status.ToString(), r.HeatBufferC, r.ColdBufferC, r.HumidityBufferPct, r.UpdatedAt }, ct);

    public async Task LockAsync(int roomId, CancellationToken ct)
    {
        var found = await QuerySingleOrDefaultAsync<int?>("SELECT id FROM storage_rooms WHERE id = @roomId FOR UPDATE", new { roomId }, ct);
        if (found is null) throw new Application.NotFoundException("Room", roomId);
    }

    public async Task<bool> CodeExistsAsync(string code, int? exceptId, CancellationToken ct) =>
        await ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM storage_rooms WHERE code = @code AND id <> COALESCE(@exceptId, -1))",
            new { code, exceptId }, ct);
}

public sealed class RequirementRepository(DbSession db) : RepositoryBase(db), IRequirementRepository
{
    private const string Columns = "id, room_id, min_temp_c, max_temp_c, min_humidity_pct, max_humidity_pct, effective_from, created_by, created_at";

    public Task<IReadOnlyList<RoomRequirement>> ListForRoomAsync(int roomId, CancellationToken ct) =>
        QueryAsync<RoomRequirement>($"SELECT {Columns} FROM room_requirements WHERE room_id = @roomId ORDER BY effective_from DESC", new { roomId }, ct);

    public Task<RoomRequirement?> GetInForceAsync(int roomId, DateTime atUtc, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<RoomRequirement>($"""
            SELECT {Columns} FROM room_requirements
            WHERE room_id = @roomId AND effective_from <= @atUtc
            ORDER BY effective_from DESC LIMIT 1
            """, new { roomId, atUtc }, ct);

    public async Task<IReadOnlyDictionary<int, RoomRequirement>> GetInForceForRoomsAsync(IReadOnlyCollection<int> roomIds, DateTime atUtc, CancellationToken ct)
    {
        if (roomIds.Count == 0) return new Dictionary<int, RoomRequirement>();
        var rows = await QueryAsync<RoomRequirement>($"""
            SELECT DISTINCT ON (room_id) {Columns} FROM room_requirements
            WHERE room_id = ANY(@ids) AND effective_from <= @atUtc
            ORDER BY room_id, effective_from DESC
            """, new { ids = roomIds.ToArray(), atUtc }, ct);
        return rows.ToDictionary(r => r.RoomId);
    }

    public Task<RoomRequirement?> GetAsync(int id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<RoomRequirement>($"SELECT {Columns} FROM room_requirements WHERE id = @id", new { id }, ct);

    public Task<int> AddAsync(RoomRequirement r, CancellationToken ct) =>
        ScalarAsync<int>("""
            INSERT INTO room_requirements (room_id, min_temp_c, max_temp_c, min_humidity_pct, max_humidity_pct, effective_from, created_by, created_at)
            VALUES (@RoomId, @MinTempC, @MaxTempC, @MinHumidityPct, @MaxHumidityPct, @EffectiveFrom, @CreatedBy, @CreatedAt)
            RETURNING id
            """, r, ct);
}

public sealed class ProductRepository(DbSession db) : RepositoryBase(db), IProductRepository
{
    private const string Columns = "id, sku, name, unit_of_measure, volume_per_unit_m3, min_temp_c, max_temp_c, min_humidity_pct, max_humidity_pct, is_active";

    public Task<IReadOnlyList<Product>> ListAsync(bool includeInactive, CancellationToken ct) =>
        QueryAsync<Product>($"SELECT {Columns} FROM products {(includeInactive ? "" : "WHERE is_active")} ORDER BY sku", null, ct);

    public Task<Product?> GetAsync(int id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<Product>($"SELECT {Columns} FROM products WHERE id = @id", new { id }, ct);

    public Task<IReadOnlyList<Product>> GetManyAsync(IReadOnlyCollection<int> ids, CancellationToken ct) =>
        QueryAsync<Product>($"SELECT {Columns} FROM products WHERE id = ANY(@ids)", new { ids = ids.ToArray() }, ct);

    public async Task<bool> SkuExistsAsync(string sku, int? exceptId, CancellationToken ct) =>
        await ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM products WHERE sku = @sku AND id <> COALESCE(@exceptId, -1))", new { sku, exceptId }, ct);

    public Task<int> CreateAsync(Product p, CancellationToken ct) =>
        ScalarAsync<int>("""
            INSERT INTO products (sku, name, unit_of_measure, volume_per_unit_m3, min_temp_c, max_temp_c, min_humidity_pct, max_humidity_pct, is_active)
            VALUES (@Sku, @Name, @UnitOfMeasure, @VolumePerUnitM3, @MinTempC, @MaxTempC, @MinHumidityPct, @MaxHumidityPct, @IsActive)
            RETURNING id
            """, p, ct);

    public Task UpdateAsync(Product p, CancellationToken ct) =>
        ExecuteAsync("""
            UPDATE products SET sku = @Sku, name = @Name, unit_of_measure = @UnitOfMeasure, volume_per_unit_m3 = @VolumePerUnitM3,
                   min_temp_c = @MinTempC, max_temp_c = @MaxTempC, min_humidity_pct = @MinHumidityPct,
                   max_humidity_pct = @MaxHumidityPct, is_active = @IsActive
            WHERE id = @Id
            """, p, ct);
}

public sealed class AlertRuleRepository(DbSession db) : RepositoryBase(db), IAlertRuleRepository
{
    private const string Columns = "id, code, name, metric, direction, basis, margin, forecast_horizon_hours, severity, is_active, description";

    public Task<IReadOnlyList<AlertRule>> ListAsync(CancellationToken ct) =>
        QueryAsync<AlertRule>($"SELECT {Columns} FROM alert_rules ORDER BY id", null, ct);

    public Task<AlertRule?> GetAsync(int id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<AlertRule>($"SELECT {Columns} FROM alert_rules WHERE id = @id", new { id }, ct);

    public Task UpdateAsync(AlertRule r, CancellationToken ct) =>
        ExecuteAsync("""
            UPDATE alert_rules SET margin = @Margin, forecast_horizon_hours = @ForecastHorizonHours, severity = @Severity, is_active = @IsActive
            WHERE id = @Id
            """, new { r.Id, r.Margin, r.ForecastHorizonHours, Severity = r.Severity.ToString(), r.IsActive }, ct);
}
