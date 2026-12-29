namespace ColdGuard.Domain.Rules;

/// <summary>
/// The conditions a room must actually hold right now: the room's own requirement narrowed by
/// every product currently stored in it. A room set to 2–8 °C that holds a product needing 2–6 °C
/// really has an upper limit of 6 °C - it is "already near its upper limit".
/// </summary>
public sealed record StorageEnvelope(
    decimal MinTempC,
    decimal MaxTempC,
    decimal MinHumidityPct,
    decimal MaxHumidityPct,
    IReadOnlyList<string> LimitedBy)
{
    public bool IsEmpty => MinTempC > MaxTempC || MinHumidityPct > MaxHumidityPct;

    public static StorageEnvelope Compute(RoomRequirement requirement, IEnumerable<Product> storedProducts)
    {
        var minT = requirement.MinTempC;
        var maxT = requirement.MaxTempC;
        var minH = requirement.MinHumidityPct;
        var maxH = requirement.MaxHumidityPct;
        var limitedBy = new List<string>();

        foreach (var p in storedProducts)
        {
            var narrowed = false;
            if (p.MinTempC > minT) { minT = p.MinTempC; narrowed = true; }
            if (p.MaxTempC < maxT) { maxT = p.MaxTempC; narrowed = true; }
            if (p.MinHumidityPct is { } pMinH && pMinH > minH) { minH = pMinH; narrowed = true; }
            if (p.MaxHumidityPct is { } pMaxH && pMaxH < maxH) { maxH = pMaxH; narrowed = true; }
            if (narrowed) limitedBy.Add(p.Sku);
        }

        return new StorageEnvelope(minT, maxT, minH, maxH, limitedBy);
    }

    /// <summary>
    /// Would adding this product leave a room with conditions nobody can satisfy?
    /// Used by the stock service to refuse incompatible stock before it is stored.
    /// </summary>
    public StorageEnvelope With(Product product) =>
        Compute(
            new RoomRequirement { MinTempC = MinTempC, MaxTempC = MaxTempC, MinHumidityPct = MinHumidityPct, MaxHumidityPct = MaxHumidityPct },
            new[] { product }) with { LimitedBy = LimitedBy.Concat(new[] { product.Sku }).Distinct().ToList() };
}

/// <summary>
/// The outside conditions a room can survive. We do not have sensors inside the rooms, so the
/// model is: a room's refrigeration can hold its envelope while the outside air stays within
/// envelope ± the room's buffers. Buffers are an engineering rating entered per room.
/// </summary>
public sealed record RoomExposure(StorageEnvelope Envelope, decimal HeatBufferC, decimal ColdBufferC, decimal HumidityBufferPct)
{
    public decimal WithstandLimit(Metric metric, Direction direction) => (metric, direction) switch
    {
        (Metric.Temperature, Direction.High) => Envelope.MaxTempC + HeatBufferC,
        (Metric.Temperature, Direction.Low) => Envelope.MinTempC - ColdBufferC,
        (Metric.Humidity, Direction.High) => Math.Min(100m, Envelope.MaxHumidityPct + HumidityBufferPct),
        (Metric.Humidity, Direction.Low) => Math.Max(0m, Envelope.MinHumidityPct - HumidityBufferPct),
        _ => throw new ArgumentOutOfRangeException(nameof(metric), $"{metric}/{direction} has no withstand limit")
    };
}
