// Alerts: the list on the left, the full explanation of one alert on the right.

import { api } from './api.js';
import { alertLine, summary } from './board.js';
import { html, $, num, openForm, toast, when } from './ui.js';

const STATES = ['Active', 'Open', 'Acknowledged', 'Resolved'];
const filter = { state: 'Active', severity: '' };

const EVENTS = {
  Raised: 'Raised', Escalated: 'Became critical', ForecastConfirmed: 'Forecast came true', Reminder: 'Reminder sent',
  Acknowledged: 'Acknowledged', Resolved: 'Resolved', Reopened: 'Opened again'
};
const REASONS = {
  ConditionCleared: 'the weather returned to safe values', ForecastWithdrawn: 'the forecast changed', ForecastNotRealised: 'the forecast did not come true',
  DataRestored: 'weather data is arriving again', ManuallyResolved: 'a manager closed it'
};

export async function alertsPage(main, { id, isStaff, isManager, reload }) {
  const list = await api.alerts({ ...filter, pageSize: 100 });
  const chosen = id ?? (matchMedia('(min-width: 900px)').matches ? list.items[0]?.id : undefined);
  const audit = chosen ? await api.alertAudit(chosen) : null;

  main.innerHTML = html`
    <h1>Alerts</h1>
    <div class="filters">
      <fieldset class="choice"><legend class="hidden">State</legend>
        ${STATES.map(s => html`<label><input type="radio" name="state" value="${s}" ${filter.state === s ? 'checked' : ''}> ${s}</label>`)}</fieldset>
      <label class="inline">Severity <select id="severity">
        ${[['', 'Any'], ['Critical', 'Critical'], ['Warning', 'Warning']].map(([v, t]) => html`<option value="${v}" ${filter.severity === v ? 'selected' : ''}>${t}</option>`)}</select></label>
    </div>
    <div class="split alerts ${id ? 'has-detail' : ''}">
      <section class="list">
        ${list.items.length ? html`<ul class="alert-lines">${list.items.map(alertLine)}</ul>
            ${list.totalCount > list.items.length && html`<p>Showing the first ${list.items.length} of ${list.totalCount}.</p>`}`
          : html`<p class="empty">${filter.state === 'Active' ? 'Nothing needs attention right now.' : 'No alerts match this filter.'}</p>`}
      </section>
      <section class="detail">${audit && detail(audit, isStaff, isManager)}</section>
    </div>`;

  if (chosen) $(`a[href="#/alerts/${chosen}"]`, $('.list'))?.setAttribute('aria-current', 'true');
  main.querySelectorAll('[name=state]').forEach(r => r.onchange = () => { filter.state = r.value; go(); });
  $('#severity').onchange = e => { filter.severity = e.target.value; go(); };
  const go = () => location.hash === '#/alerts' ? reload() : (location.hash = '#/alerts');

  const act = (button, title, hint, call, done) => {
    const el = $(button);
    if (el) el.onclick = () => openForm({
      title, action: title,
      body: html`<p>${hint}</p><label>Note (optional)<textarea name="note" rows="3" maxlength="1000"></textarea></label>`,
      async submit(f) { await call(chosen, f.note); toast(done); reload(); }
    });
  };
  act('#ack', 'Acknowledge', 'This tells everyone you are on it. Reminders stop unless the alert becomes critical.', api.acknowledge, 'Alert acknowledged.');
  act('#resolve', 'Resolve', 'Close this only if the situation is over. If the weather is still past the limit, a new alert is raised.', api.resolve, 'Alert resolved.');
}

function detail({ alert: a, rule, triggerReading, evaluationSnapshot: snap, timeline, acknowledgements }, isStaff, isManager) {
  const zone = snap?.location?.timeZone ?? 'UTC';
  const unit = a.metric === 'Humidity' ? '%' : ' °C';
  const env = snap?.effectiveEnvelope;
  const hold = env && (a.metric === 'Humidity' ? [env.minHumidityPct, env.maxHumidityPct] : [env.minTempC, env.maxTempC]);
  return html`
    <a class="back" href="#/alerts">Back to the list</a>
    <h2>${a.roomCode ?? a.locationName}: ${summary(a)}</h2>
    <p class="tag ${a.severity === 'Critical' ? 'crit' : 'warn'}">${a.severity}, ${a.state.toLowerCase()}</p>
    <div class="actions">
      ${isStaff && a.state === 'Open' && html`<button id="ack" class="primary">Acknowledge</button>`}
      ${isManager && a.state !== 'Resolved' && html`<button id="resolve">Resolve</button>`}
      ${isStaff && a.roomId && html`<a class="button" href="#/rooms/${a.roomId}">Open room</a>`}
    </div>

    ${hold && snap.withstandLimit != null && html`
      <h3>Why it was raised</h3>
      ${ruler(a, hold, snap, unit)}
      <ol class="why">
        <li>The room must hold <b>${num(hold[0])} to ${num(hold[1])}${unit}</b>${env.narrowedByProducts?.length ? `, because of ${env.narrowedByProducts.join(', ')}` : ''}.</li>
        <li>Its cooling copes until the outside air reaches <b>${num(snap.withstandLimit)}${unit}</b>.</li>
        <li>The rule "${rule.name}" fires at <b>${num(snap.firePoint)}${unit}</b>.</li>
        <li>${triggerReading?.kind === 'Forecast' ? 'The forecast for' : 'The reading at'} ${when(a.triggerValidAtUtc, zone)} ${triggerReading?.kind === 'Forecast' ? 'is' : 'was'} <b>${num(a.triggerValue)}${unit}</b>.</li>
      </ol>`}
    ${!hold && html`<p>${a.message}</p>`}

    <h3>What happened</h3>
    <ul class="timeline">
      ${timeline.map(e => html`<li class="${e.severity === 'Critical' ? 'crit' : 'warn'}"><time>${when(e.occurredAtUtc, zone)}</time> ${EVENTS[e.eventType] ?? e.eventType}</li>`)}
    </ul>
    ${a.resolutionReason && html`<p>Closed because ${REASONS[a.resolutionReason] ?? a.resolutionReason}.</p>`}
    ${acknowledgements.length > 0 && html`<h3>Notes</h3><ul class="notes">${acknowledgements.map(k => html`<li><b>${k.username}</b>, ${when(k.acknowledgedAtUtc, zone)}<br>${k.note || 'No note'}</li>`)}</ul>`}`;
}

/** The four numbers of an alert on one scale, in the same colours as the wall. */
function ruler(a, hold, snap, unit) {
  const all = [...hold, snap.withstandLimit, snap.firePoint, a.triggerValue];
  const lo = Math.min(...all), hi = Math.max(...all), pad = (hi - lo) * 0.08 || 1;
  const x = v => (v - lo + pad) / (hi - lo + 2 * pad) * 100;
  const [near, far] = a.direction === 'High' ? [hold[1], snap.withstandLimit] : [snap.withstandLimit, hold[0]];
  return html`
    <div class="ruler" aria-hidden="true">
      <i class="foam" style="left:${x(near)}%;width:${Math.max(0, x(far) - x(near))}%"></i>
      <i class="core" style="left:${x(hold[0])}%;width:${x(hold[1]) - x(hold[0])}%"></i>
      <b class="${x(a.triggerValue) > 70 ? 'flip' : ''}" style="left:${x(a.triggerValue)}%"><span>${num(a.triggerValue)}${unit}</span></b>
    </div>`;
}
