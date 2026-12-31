// Alert rules as the server holds them. Administrators can tune them here.

import { api } from './api.js';
import { html, $$, $, num, openForm, toast } from './ui.js';

export async function rulesPage(main, { isAdmin, isManager, reload }) {
  const [rules, accuracy] = await Promise.all([api.rules(), isManager ? api.accuracy() : null]);
  const unit = r => r.metric === 'Humidity' ? ' points' : '°';
  const fires = r => r.metric === 'DataFreshness' ? 'When weather stops arriving'
    : r.margin > 0 ? `${num(r.margin)}${unit(r)} before the limit`
    : r.margin < 0 ? `${num(-r.margin)}${unit(r)} past the limit` : 'At the limit';

  main.innerHTML = html`
    <h1>Rules</h1>
    <p class="lede">These decide when an alert is raised. The limit is worked out for each room from what it holds and how strong its cooling is.</p>
    ${accuracy && html`<p class="note">${accuracy.forecastAlerts === 0
      ? 'No forecast alerts in the last 30 days, so there is nothing to score yet.'
      : `In the last 30 days ${accuracy.forecastAlerts} alert${accuracy.forecastAlerts === 1 ? ' was' : 's were'} raised from a forecast: ${accuracy.confirmed} came true, ${accuracy.notRealised} did not, ${accuracy.withdrawn} were withdrawn and ${accuracy.stillOpen} ${accuracy.stillOpen === 1 ? 'is' : 'are'} still open.`}</p>`}
    <div class="table-scroll"><table class="rules">
      <thead><tr><th>Rule</th><th>Fires</th><th>Looks at</th><th>Severity</th><th>State</th>${isAdmin && html`<th><span class="hidden">Edit</span></th>`}</tr></thead>
      <tbody>${rules.map(r => html`<tr class="${r.isActive ? '' : 'off'}">
        <td>${r.name}<small>${r.description}</small></td>
        <td>${fires(r)}</td>
        <td>${r.metric === 'DataFreshness' ? 'Weather feed' : r.basis === 'Forecast' ? `Next ${r.forecastHorizonHours} h` : 'Measured now'}</td>
        <td><span class="tag ${r.severity === 'Critical' ? 'crit' : 'warn'}">${r.severity}</span></td>
        <td>${r.isActive ? 'On' : 'Off'}</td>
        ${isAdmin && html`<td><button data-edit="${r.id}" aria-label="Edit ${r.name}">Edit</button></td>`}</tr>`)}</tbody>
    </table></div>`;

  $$('[data-edit]', main).forEach(b => b.onclick = () => {
    const r = rules.find(x => x.id === Number(b.dataset.edit));
    openForm({
      title: r.name, action: 'Save rule',
      body: html`
        <label>Margin before the limit (negative means past it)<input name="margin" type="number" step="any" min="-50" max="50" required value="${r.margin}"></label>
        ${r.basis === 'Forecast' && html`<label>Hours ahead<input name="hours" type="number" min="1" max="168" required value="${r.forecastHorizonHours}"></label>`}
        <label>Severity<select name="severity">${['Warning', 'Critical'].map(s => html`<option ${s === r.severity ? 'selected' : ''}>${s}</option>`)}</select></label>
        <label class="inline"><input type="checkbox" name="on" ${r.isActive ? 'checked' : ''}> Rule is on</label>`,
      async submit(f) {
        await api.updateRule(r.id, { margin: Number(f.margin), forecastHorizonHours: f.hours ? Number(f.hours) : null, severity: f.severity, isActive: f.on === 'on' });
        toast('Rule saved. It applies from the next weather check.');
        reload();
      }
    });
  });
}
