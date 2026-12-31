// One room: its weather exposure, its stock, and the actions a role may take.

import { api } from './api.js';
import { bindChart, chart } from './chart.js';
import { limitsOf, marginsFrom, standing } from './limits.js';
import { alertLine } from './board.js';
import { html, $, num, openForm, range, toast, when } from './ui.js';

export async function roomPage(main, { id, isManager, reload }) {
  const room = await api.room(id);
  const [stock, movements, requirements, locations, rules, alerts, products, observed, forecast] = await Promise.all([
    api.stock(id), api.movements(id), api.requirements(id), api.locations(), api.rules(),
    api.alerts({ state: 'Active', roomId: id }), api.products(),
    api.observations(room.locationId, new Date(Date.now() - 24 * 36e5).toISOString()), api.forecast(room.locationId)
  ]);
  const place = locations.find(l => l.id === room.locationId);
  const zone = place.timeZone;
  const limits = limitsOf(room, stock);
  const readings = [...observed, ...forecast];
  const current = observed.at(-1);
  const s = limits && current ? standing(limits, current.temperatureC, marginsFrom(rules)) : null;
  const full = stock.usedM3 / stock.capacityM3 * 100;

  main.innerHTML = html`
    <nav class="crumb"><a href="#/">All rooms</a></nav>
    <header class="room-head">
      <div>
        <h1>${room.code}</h1>
        <p class="lede">${room.name}, ${room.locationName}</p>
      </div>
      <div class="actions">
        <button class="primary" id="move" ${room.status === 'Decommissioned' ? 'disabled' : ''}>Record stock</button>
        ${isManager && html`<button id="require">Set requirement</button><button id="status">Change status</button>`}
      </div>
    </header>

    <dl class="facts">
      <div><dt>Status</dt><dd>${room.status}</dd></div>
      <div><dt>Must hold</dt><dd>${limits ? range(limits.coreMin, limits.coreMax, '°C') : 'Not set'}</dd></div>
      <div><dt>Outside now</dt><dd>${current ? `${num(current.temperatureC)} °C` : 'No reading'}</dd></div>
      <div class="${s?.level ?? ''}"><dt>${s?.side === 'cold' ? 'Before cold limit' : 'Before heat limit'}</dt><dd>${!s ? 'Unknown' : s.spare <= 0 ? `${num(-s.spare)}° past` : `${num(s.spare)}° to spare`}</dd></div>
    </dl>

    ${limits?.narrowedBy.length > 0 && html`
      <p class="note">The room is set for ${range(room.currentRequirement.minTempC, room.currentRequirement.maxTempC, '°C')}, but
        ${limits.narrowedBy.join(', ')} in stock ${limits.narrowedBy.length === 1 ? 'needs' : 'need'} a tighter range. The tighter range applies.</p>`}
    ${alerts.items.length > 0 && html`<ul class="alert-lines">${alerts.items.map(alertLine)}</ul>`}

    <div class="split">
      <div>
        <section>
          <h2>Outside temperature</h2>
          ${limits ? chart({ readings, key: 'temperatureC', high: limits.hot, low: limits.cold, unit: '°C', zone, label: `Outside temperature in ${room.locationName} against limits of ${num(limits.cold)} and ${num(limits.hot)} °C` })
                   : html`<p class="empty">Set a requirement to see how the weather compares with this room.</p>`}
        </section>
        <section>
          <h2>Outside humidity</h2>
          ${limits ? chart({ readings, key: 'humidityPct', high: limits.damp, low: limits.dry, unit: '%', zone, label: `Outside humidity in ${room.locationName}` })
                   : html`<p class="empty">Set a requirement first.</p>`}
        </section>
      </div>

      <div>
        <section>
          <h2>In the room</h2>
          <div class="fill" role="img" aria-label="${num(full, 0)} percent full"><i style="width:${Math.min(100, full)}%"></i></div>
          <p>${num(stock.usedM3)} of ${num(stock.capacityM3)} m³ used, ${num(stock.freeM3)} m³ free</p>
          ${stock.lines.length ? html`
            <table>
              <thead><tr><th>Product</th><th class="n">Quantity</th><th class="n">m³</th></tr></thead>
              <tbody>${stock.lines.map(l => html`<tr><td>${l.productName}<small>${l.sku}</small></td><td class="n">${num(l.quantity, 3)} ${l.unitOfMeasure}</td><td class="n">${num(l.volumeM3)}</td></tr>`)}</tbody>
            </table>` : html`<p class="empty">The room is empty. Record stock to fill it.</p>`}
        </section>
        <section>
          <h2>Latest movements</h2>
          ${movements.items.length ? html`
            <table>
              <thead><tr><th>When</th><th>Product</th><th class="n">Change</th></tr></thead>
              <tbody>${movements.items.map(m => html`<tr>
                <td>${when(m.occurredAtUtc, zone, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })}<small>${m.recordedByName}</small></td>
                <td>${m.sku}<small>${m.reference ?? ''}</small></td>
                <td class="n">${m.direction === 'In' ? '+' : '\u2212'}${num(m.quantity, 3)}</td></tr>`)}</tbody>
            </table>` : html`<p class="empty">No stock has moved yet.</p>`}
        </section>
        <section>
          <h2>Requirement history</h2>
          ${requirements.length ? html`
            <table>
              <thead><tr><th>From</th><th class="n">Temperature</th><th class="n">Humidity</th></tr></thead>
              <tbody>${requirements.map(r => html`<tr>
                <td>${when(r.effectiveFromUtc, zone, { day: 'numeric', month: 'short', year: 'numeric' })}</td>
                <td class="n">${range(r.minTempC, r.maxTempC, '°C')}</td>
                <td class="n">${range(r.minHumidityPct, r.maxHumidityPct, '%')}</td></tr>`)}</tbody>
            </table>` : html`<p class="empty">No requirement set.</p>`}
        </section>
      </div>
    </div>`;

  if (limits && readings.length > 1) {
    bindChart(main, readings, 'temperatureC', '°C', zone);
    bindChart(main, readings, 'humidityPct', '%', zone);
  }

  $('#move').onclick = () => openForm({
    title: `Record stock in ${room.code}`,
    action: 'Record stock',
    body: html`
      <fieldset class="choice"><legend>Direction</legend>
        <label><input type="radio" name="direction" value="In" checked> Coming in</label>
        <label><input type="radio" name="direction" value="Out"> Going out</label></fieldset>
      <label>Product<select name="productId" required>${products.map(p => html`<option value="${p.id}">${p.name} (${num(p.minTempC)} to ${num(p.maxTempC)} °C)</option>`)}</select></label>
      <label>Quantity<input name="quantity" type="number" min="0.001" step="any" required></label>
      <label>Reference (optional)<input name="reference" maxlength="100" placeholder="GRN-1009"></label>`,
    async submit(f) {
      await api.recordMovement(id, { productId: Number(f.productId), quantity: Number(f.quantity), direction: f.direction, reference: f.reference || null, note: null });
      toast('Stock recorded.');
      reload();
    }
  });

  if (!isManager) return;

  $('#require').onclick = () => {
    const r = room.currentRequirement;
    openForm({
      title: `Set requirement for ${room.code}`,
      action: 'Set requirement',
      body: html`
        <p>This takes effect now. The old requirement stays in the history.</p>
        <div class="pair"><label>Lowest °C<input name="minTempC" type="number" step="any" required value="${r?.minTempC}"></label>
        <label>Highest °C<input name="maxTempC" type="number" step="any" required value="${r?.maxTempC}"></label></div>
        <div class="pair"><label>Lowest humidity %<input name="minHumidityPct" type="number" step="any" min="0" max="100" required value="${r?.minHumidityPct}"></label>
        <label>Highest humidity %<input name="maxHumidityPct" type="number" step="any" min="0" max="100" required value="${r?.maxHumidityPct}"></label></div>`,
      async submit(f) {
        await api.addRequirement(id, { ...Object.fromEntries(Object.entries(f).map(([k, v]) => [k, Number(v)])), effectiveFromUtc: null });
        toast('Requirement set.');
        reload();
      }
    });
  };

  $('#status').onclick = () => openForm({
    title: `Change status of ${room.code}`,
    action: 'Change status',
    body: html`
      <label>Status<select name="status">${['Active', 'Maintenance', 'Offline', 'Decommissioned'].map(v => html`<option ${v === room.status ? 'selected' : ''}>${v}</option>`)}</select></label>
      <label>Reason (optional)<textarea name="reason" maxlength="500" rows="3"></textarea></label>`,
    async submit(f) {
      await api.changeStatus(id, { status: f.status, reason: f.reason || null });
      toast('Status changed.');
      reload();
    }
  });
}
