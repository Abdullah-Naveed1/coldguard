// The same limit arithmetic as RoomExposure.WithstandLimit in ColdGuard.Domain.
// It is used here only to draw; the server alone decides when an alert is raised.

export function limitsOf(room, stock) {
  const r = stock?.effectiveConditions ?? room.currentRequirement;
  if (!r) return null;
  return {
    coreMin: r.minTempC, coreMax: r.maxTempC,
    hot: r.maxTempC + room.heatBufferC,
    cold: r.minTempC - room.coldBufferC,
    humidityMin: r.minHumidityPct, humidityMax: r.maxHumidityPct,
    damp: Math.min(100, r.maxHumidityPct + room.humidityBufferPct),
    dry: Math.max(0, r.minHumidityPct - room.humidityBufferPct),
    narrowedBy: stock?.effectiveConditions?.narrowedByProducts ?? []
  };
}

/** Warning margins come from the live alert rules, so tuning a rule also changes the picture. */
export function marginsFrom(rules) {
  const margin = code => rules.find(r => r.code === code && r.isActive)?.margin ?? 0;
  return { hot: margin('TEMP_HIGH_OBS_WARN'), cold: margin('TEMP_LOW_OBS_WARN') };
}

/** How the outside temperature stands against one room: level, side, and degrees to spare. */
export function standing(limits, temperature, margins) {
  const toHot = limits.hot - temperature;
  const toCold = temperature - limits.cold;
  const side = toHot <= toCold ? 'hot' : 'cold';
  const spare = Math.min(toHot, toCold);
  return { side, spare, level: spare <= 0 ? 'crit' : spare <= margins[side] ? 'warn' : 'ok' };
}
