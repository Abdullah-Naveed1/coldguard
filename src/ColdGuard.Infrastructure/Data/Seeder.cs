using ColdGuard.Application.Abstractions;
using Dapper;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace ColdGuard.Infrastructure.Data;

public sealed class SeedOptions
{
    public const string Section = "Seed";
    public string AdminUsername { get; set; } = "admin";
    /// <summary>Required on first start. Supply it through user-secrets or an environment variable, never in git.</summary>
    public string? AdminPassword { get; set; }
    /// <summary>Adds sample regions, cities, rooms, products, stock and users. For development and the demo only.</summary>
    public bool DemoData { get; set; }
    public string? DemoPassword { get; set; }
}

/// <summary>Runs once, on an empty database. Never overwrites existing data.</summary>
public sealed class Seeder(NpgsqlDataSource dataSource, IPasswordHasher hasher, IOptions<SeedOptions> options, ILogger<Seeder> logger)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        var o = options.Value;
        await using var c = await dataSource.OpenConnectionAsync(ct);
        if (await c.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM users)"))
            return;

        if (string.IsNullOrWhiteSpace(o.AdminPassword) || o.AdminPassword.Length < 10)
        {
            logger.LogError("No users exist and Seed:AdminPassword is missing or shorter than 10 characters. " +
                            "Set it (see README) and restart; nobody can log in until then.");
            return;
        }

        await using var tx = await c.BeginTransactionAsync(ct);
        var adminId = await c.ExecuteScalarAsync<int>(
            "INSERT INTO users (username, display_name, password_hash, role) VALUES (@u, 'Administrator', @h, 'Administrator') RETURNING id",
            new { u = o.AdminUsername.ToLowerInvariant(), h = hasher.Hash(o.AdminPassword) }, tx);
        logger.LogInformation("Created administrator account '{User}'", o.AdminUsername);

        if (o.DemoData)
        {
            if (string.IsNullOrWhiteSpace(o.DemoPassword) || o.DemoPassword.Length < 10)
                logger.LogWarning("Seed:DemoData is on but Seed:DemoPassword is missing; demo data skipped");
            else
                await SeedDemoAsync(c, tx, adminId, hasher.Hash(o.DemoPassword));
        }
        await tx.CommitAsync(ct);
    }

    private async Task SeedDemoAsync(NpgsqlConnection c, NpgsqlTransaction tx, int adminId, string demoHash)
    {
        var south = await c.ExecuteScalarAsync<int>("INSERT INTO regions (name) VALUES ('South') RETURNING id", transaction: tx);
        var north = await c.ExecuteScalarAsync<int>("INSERT INTO regions (name) VALUES ('North') RETURNING id", transaction: tx);

        async Task<int> Location(int region, string name, decimal lat, decimal lon) =>
            await c.ExecuteScalarAsync<int>("""
                INSERT INTO locations (region_id, name, country_code, latitude, longitude, time_zone, created_at)
                VALUES (@region, @name, 'PK', @lat, @lon, 'Asia/Karachi', now()) RETURNING id
                """, new { region, name, lat, lon }, tx);

        var karachi = await Location(south, "Karachi", 24.86080m, 67.01040m);
        var quetta = await Location(south, "Quetta", 30.18340m, 67.00140m);
        var lahore = await Location(north, "Lahore", 31.55800m, 74.35070m);
        var multan = await Location(north, "Multan", 30.15750m, 71.52490m);
        var islamabad = await Location(north, "Islamabad", 33.68440m, 73.04790m);

        async Task<int> Room(int loc, string code, string name, decimal cap, decimal heat, decimal cold, decimal hum,
            decimal minT, decimal maxT, decimal minH, decimal maxH)
        {
            var id = await c.ExecuteScalarAsync<int>("""
                INSERT INTO storage_rooms (location_id, code, name, capacity_m3, status, heat_buffer_c, cold_buffer_c, humidity_buffer_pct)
                VALUES (@loc, @code, @name, @cap, 'Active', @heat, @cold, @hum) RETURNING id
                """, new { loc, code, name, cap, heat, cold, hum }, tx);
            await c.ExecuteAsync("""
                INSERT INTO room_requirements (room_id, min_temp_c, max_temp_c, min_humidity_pct, max_humidity_pct, effective_from, created_by)
                VALUES (@id, @minT, @maxT, @minH, @maxH, now() - interval '30 days', @adminId)
                """, new { id, minT, maxT, minH, maxH, adminId }, tx);
            return id;
        }

        // Buffers are the engineering rating of each room's plant: e.g. KHI-CH-01 (2–8 °C) copes with outside air up to 8 + 30 = 38 °C.
        var khiCh = await Room(karachi, "KHI-CH-01", "Karachi pharma chiller", 400, 30, 12, 20, 2, 8, 35, 70);
        var khiFz = await Room(karachi, "KHI-FZ-01", "Karachi freezer", 600, 62, 60, 25, -25, -18, 30, 80);
        var uetCh = await Room(quetta, "UET-CH-01", "Quetta chiller", 250, 32, 6, 20, 2, 8, 35, 70);
        var lheCh = await Room(lahore, "LHE-CH-01", "Lahore dairy chiller", 300, 34, 8, 20, 0, 4, 40, 80);
        var muxCh = await Room(multan, "MUX-CH-01", "Multan fruit store", 500, 30, 10, 60, 10, 14, 85, 95);
        var isbCh = await Room(islamabad, "ISB-CH-01", "Islamabad pharma chiller", 200, 30, 12, 20, 2, 8, 35, 70);

        async Task<int> Product(string sku, string name, string uom, decimal vol, decimal minT, decimal maxT, decimal? minH, decimal? maxH) =>
            await c.ExecuteScalarAsync<int>("""
                INSERT INTO products (sku, name, unit_of_measure, volume_per_unit_m3, min_temp_c, max_temp_c, min_humidity_pct, max_humidity_pct)
                VALUES (@sku, @name, @uom, @vol, @minT, @maxT, @minH, @maxH) RETURNING id
                """, new { sku, name, uom, vol, minT, maxT, minH, maxH }, tx);

        var vaccine = await Product("VAC-MMR", "MMR vaccine (10-dose box)", "box", 0.002m, 2, 8, null, null);
        var insulin = await Product("INS-GLAR", "Insulin glargine pens (pack of 5)", "pack", 0.001m, 2, 6, null, null);
        var milk = await Product("DAIRY-UHT1", "Fresh milk 1 L (crate of 12)", "crate", 0.03m, 1, 4, null, null);
        var iceCream = await Product("ICE-VAN5", "Vanilla ice cream 5 L tub", "tub", 0.006m, -25, -18, null, null);
        var chicken = await Product("FZ-CHK10", "Frozen chicken 10 kg case", "case", 0.025m, -22, -18, null, null);
        var mango = await Product("FRT-MANGO", "Chaunsa mango crate 10 kg", "crate", 0.04m, 10, 13, 85, 95);

        async Task Stock(int room, int product, decimal qty, string reference) =>
            await c.ExecuteAsync("""
                INSERT INTO stock_movements (room_id, product_id, quantity, direction, occurred_at, recorded_by, reference)
                VALUES (@room, @product, @qty, 'In', now() - interval '7 days', @adminId, @reference)
                """, new { room, product, qty, adminId, reference }, tx);

        await Stock(khiCh, vaccine, 20000, "GRN-1001");
        // Insulin narrows KHI-CH-01 from 2–8 °C to 2–6 °C: the room is now "near its upper limit".
        await Stock(khiCh, insulin, 15000, "GRN-1002");
        await Stock(khiFz, iceCream, 30000, "GRN-1003");
        await Stock(khiFz, chicken, 8000, "GRN-1004");
        await Stock(uetCh, vaccine, 12000, "GRN-1005");
        await Stock(lheCh, milk, 4000, "GRN-1006");
        await Stock(muxCh, mango, 6000, "GRN-1007");
        await Stock(isbCh, insulin, 9000, "GRN-1008");

        async Task<int> User(string username, string display, string role, int? region) =>
            await c.ExecuteScalarAsync<int>("""
                INSERT INTO users (username, display_name, password_hash, role, region_id)
                VALUES (@username, @display, @demoHash, @role, @region) RETURNING id
                """, new { username, display, demoHash, role, region }, tx);

        await User("manager.south", "Sana (South regional manager)", "RegionalManager", south);
        await User("manager.north", "Bilal (North regional manager)", "RegionalManager", north);
        var opKhi = await User("operator.karachi", "Ahmed (Karachi operator)", "RoomOperator", null);
        var opLhe = await User("operator.lahore", "Hina (Lahore operator)", "RoomOperator", null);
        await User("integration.erp", "ERP integration account", "Integration", null);

        await c.ExecuteAsync("INSERT INTO room_operator_assignments (user_id, room_id) VALUES (@u, @r)",
            new[] { new { u = opKhi, r = khiCh }, new { u = opKhi, r = khiFz }, new { u = opLhe, r = lheCh } }, tx);

        logger.LogInformation("Demo data created: 2 regions, 5 locations, 6 rooms, 6 products, 6 users");
    }
}
