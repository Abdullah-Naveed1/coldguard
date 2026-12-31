// Drill: push the weather simulator to see the system react. Administrators only.

import { api } from './api.js';
import { html, $, num, toast } from './ui.js';

export async function drillPage(main) {
  const locations = await api.locations();
  main.innerHTML = html`
    <h1>Drill</h1>
    <p class="lede">Change the simulated weather and watch which rooms are at risk. This works only while the server uses the weather simulator, never on real weather.</p>
    <div class="split even">
      <section>
        <h2>Change the weather</h2>
        <form id="weather">
          <label>City<select name="locationId">${locations.map(l => html`<option value="${l.id}">${l.name}</option>`)}</select></label>
          <label>Temperature shift <output id="shift">+30°</output><input name="temperature" type="range" min="-40" max="40" value="30"></label>
          <label>Humidity shift <output id="damp">0%</output><input name="humidity" type="range" min="-60" max="60" value="0"></label>
          <fieldset class="choice"><legend>Applies to</legend>
            <label><input type="radio" name="scope" value="forecast" checked> Forecast only</label>
            <label><input type="radio" name="scope" value="both"> Right now as well</label></fieldset>
          <p><small>The simulator keeps one measured reading per minute. After a change to the weather right now, wait a minute before the next one.</small></p>
          <label>For how many hours<input name="hours" type="number" min="1" max="240" value="48" required></label>
          <div class="actions"><button class="primary">Start drill</button><button type="button" id="clear">Return to normal weather</button></div>
        </form>
      </section>
      <section>
        <h2>Break the weather feed</h2>
        <form id="failure">
          <fieldset class="choice stack"><legend>Provider behaviour</legend>
            ${[['None', 'Working'], ['Timeout', 'Does not answer'], ['RateLimited', 'Refuses: too many requests'], ['Down', 'Out of service']]
              .map(([v, t], i) => html`<label><input type="radio" name="mode" value="${v}" ${i === 0 ? 'checked' : ''}> ${t}</label>`)}</fieldset>
          <div class="actions"><button>Apply and check weather</button></div>
        </form>
        <div class="drill-result">
          <h2>Last weather check</h2>
          <p id="result" role="status">Run a drill to see what the check found.</p>
          <button type="button" id="cycle">Check weather now</button>
        </div>
      </section>
    </div>`;

  const form = $('#weather'), result = $('#result');
  const sign = v => (v > 0 ? '+' : '') + num(v);
  form.temperature.oninput = () => $('#shift').textContent = `${sign(form.temperature.value)}°`;
  form.humidity.oninput = () => $('#damp').textContent = `${sign(form.humidity.value)}%`;

  async function check(before) {
    const buttons = main.querySelectorAll('button');
    buttons.forEach(b => b.disabled = true);
    result.textContent = 'Checking the weather.';
    try {
      await before?.();
      const r = await api.runCycle(), e = r.evaluation;
      const changes = [[e.raised, 'raised'], [e.escalated, 'became critical'], [e.confirmed, 'confirmed'], [e.reopened, 'opened again'], [e.resolved, 'resolved']]
        .filter(([n]) => n > 0).map(([n, t]) => `${n} ${t}`);
      result.innerHTML = html`Weather received for ${r.locationsSucceeded} of ${r.locationsRequested} cities, ${e.roomsEvaluated} rooms checked.
        Alerts: ${changes.length ? changes.join(', ') : 'no change'}. <a href="#/">See the wall</a>`;
    } catch (err) {
      result.textContent = 'The check did not run.';
      toast(err.message, 'crit');
    } finally { buttons.forEach(b => b.disabled = false); }
  }

  form.onsubmit = e => {
    e.preventDefault();
    check(() => api.setOverride({
      locationId: Number(form.locationId.value), temperatureOffsetC: Number(form.temperature.value), humidityOffsetPct: Number(form.humidity.value),
      forecastOnly: form.scope.value === 'forecast', durationHours: Number(form.hours.value)
    }));
  };
  $('#clear').onclick = () => check(() => api.clearOverrides());
  $('#failure').onsubmit = e => { e.preventDefault(); check(() => api.setFailure(e.target.mode.value)); };
  $('#cycle').onclick = () => check();
}
