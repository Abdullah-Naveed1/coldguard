// The wall: every room drawn on one temperature scale.
// Blue core = what the room must hold. Foam = how much outside heat or cold its plant can absorb.
// The outside air is a line across each city; when it reaches the edge of the foam, the room is at risk.

import { api } from './api.js';
import { limitsOf, marginsFrom, standing } from './limits.js';
import { html, $, $$, deg, num, when, ago } from './ui.js';

const TOP = 56, BOTTOM = -32;                       // °C shown; a freezer's wall continues below
const y = t => (Math.min(TOP, Math.max(BOTTOM, t)) - BOTTOM) / (TOP - BOTTOM) * 100;

export async function boardPage(main, { user }) {
  const [locations, rooms, rules, alerts] = await Promise.all([
    api.locations(), api.rooms(), api.rules(), api.alerts({ state: 'Active', pageSize: 100 })
  ]);
  const active = rooms.filter(r => r.status === 'Active');
  const cities = locations.filter(l => rooms.some(r => r.locationId === l.id))
    .sort((a, b) => a.latitude - b.latitude);       // south to north, as on a map

  const [stocks, weather] = await Promise.all([
    Promise.all(rooms.map(r => api.stock(r.id))),
    Promise.all(cities.map(async c => {
      const [observed, forecast] = await Promise.all([
        api.observations(c.id, new Date(Date.now() - 864e5).toISOString()), api.forecast(c.id)
      ]);
      const last = observed.at(-1);
      const ahead = forecast.filter(r => new Date(r.validAtUtc) > new Date());   // hours still to come
      return ahead.length || last ? [last ?? ahead[0], ...ahead] : [];
    }))
  ]);

  if (!rooms.length) {
    main.innerHTML = html`<h1>No rooms are assigned to you yet.</h1>
      <p class="lede">Ask an administrator to assign your rooms, then reload this page.</p>`;
    return;
  }

  const margins = marginsFrom(rules);
  const view = rooms.map((room, i) => ({ room, stock: stocks[i], limits: limitsOf(room, stocks[i]) }));
  const steps = Math.max(1, ...weather.map(w => w.length));
  const zones = new Set(cities.map(c => c.timeZone));
  const zone = zones.size === 1 ? cities[0].timeZone : 'UTC';
  const readingAt = (city, step) => weather[city][Math.min(step, weather[city].length - 1)];
  const stand = (v, step) => {
    const reading = readingAt(cities.findIndex(c => c.id === v.room.locationId), step);
    return v.limits && reading && v.room.status === 'Active' ? standing(v.limits, reading.temperatureC, margins) : null;
  };
  const worstAt = step => view.reduce((w, v) => {
    const s = stand(v, step);
    return s?.level === 'crit' ? 'crit' : s?.level === 'warn' && w === 'ok' ? 'warn' : w;
  }, 'ok');

  main.innerHTML = html`
    <section class="board">
      <h1 id="headline"></h1>
      <p class="lede">Each wall is one room. The line across a city is its outside air. If the line passes the edge of the foam, the cooling can no longer keep up.</p>

      <div class="wall-scroll" tabindex="0" role="group" aria-label="Rooms against outside temperature">
        <div class="wall">
          <div class="scale" aria-hidden="true">
            ${[40, 20, 0, -20].map(t => html`<span style="bottom:${y(t)}%">${num(t)} °C</span>`)}
          </div>
          ${cities.map((c, ci) => bay(c, ci, view.filter(v => v.room.locationId === c.id)))}
        </div>
      </div>

      <div class="time">
        <button id="play" type="button" aria-pressed="false">Play forecast</button>
        <div class="track">
          <div class="heat" aria-hidden="true">${Array.from({ length: steps }, (_, s) => html`<i class="${worstAt(s)}"></i>`)}</div>
          <input id="hour" type="range" min="0" max="${steps - 1}" value="0" aria-label="Hours ahead">
        </div>
        <output id="clock" for="hour"></output>
      </div>

      <ul class="key">
        <li><i class="k-core"></i>Must hold</li>
        <li><i class="k-foam"></i>Can absorb</li>
        <li><i class="k-air"></i>Outside air</li>
        <li><i class="k-span"></i>Outside range, next ${steps - 1} hours</li>
      </ul>
    </section>

    <section class="now">
      <h2>${alerts.totalCount ? `Active alerts (${alerts.totalCount})` : 'No active alerts'}</h2>
      ${alerts.items.length
        ? html`<ul class="alert-lines">${alerts.items.slice(0, 6).map(alertLine)}</ul>
            ${alerts.totalCount > 6 && html`<a href="#/alerts">See all ${alerts.totalCount} alerts</a>`}`
        : html`<p>Weather is checked on a schedule. A new alert appears here by itself.</p>`}
    </section>`;

  function bay(city, ci, members) {
    const temps = weather[ci].map(w => w.temperatureC);
    const feed = city.weatherFeed;
    return html`
      <section class="bay" style="--n:${members.length}" data-city="${ci}" aria-label="${city.name}">
        <header>
          <h2>${city.name}</h2>
          <p class="outside"><b data-temp></b> outside</p>
          <p class="feed ${feed.status === 'Fresh' ? '' : 'late'}">
            ${feedText(feed)}</p>
        </header>
        <div class="field">
          <div class="air"></div>
          ${temps.length > 0 && html`<div class="span" style="bottom:${y(Math.min(...temps))}%;top:${100 - y(Math.max(...temps))}%"></div>`}
          ${members.map(column)}
          <div class="airline"></div>
        </div>
        <div class="feet">${members.map(foot)}</div>
      </section>`;
  }

  function column({ room, limits: l }) {
    const label = l ? `${room.code}, must hold ${range2(l.coreMin, l.coreMax)}, safe while outside air is ${range2(l.cold, l.hot)}` : `${room.code}, no requirement set`;
    return html`
      <a class="column ${room.status === 'Active' ? '' : 'idle'}" href="#/rooms/${room.id}" data-room="${room.id}" aria-label="${label}">
        ${l && html`
          <span class="foam ${l.cold < BOTTOM ? 'open' : ''}" style="bottom:${y(l.cold)}%;top:${100 - y(l.hot)}%"></span>
          <span class="limit hot" style="bottom:${y(l.hot)}%">${deg(l.hot)}</span>
          ${l.cold >= BOTTOM
            ? html`<span class="limit cold" style="bottom:${y(l.cold)}%">${deg(l.cold)}</span>`
            : html`<span class="limit cold below" style="bottom:0">to ${deg(l.cold)}</span>`}
          <span class="core" style="bottom:${y(l.coreMin)}%;height:${Math.max(3.4, y(l.coreMax) - y(l.coreMin))}%"></span>`}
      </a>`;
  }

  function foot({ room, stock, limits: l }) {
    const full = Math.round(stock.usedM3 / stock.capacityM3 * 100);
    return html`
      <a class="foot" href="#/rooms/${room.id}" data-foot="${room.id}">
        <strong>${room.code}</strong>
        <span>${l ? `Holds ${num(l.coreMin)} to ${num(l.coreMax)} °C` : 'No requirement set'}</span>
        <span>${full}% full</span>
        <em data-spare>${room.status === 'Active' ? '' : room.status}</em>
      </a>`;
  }

  const slider = $('#hour'), clock = $('#clock'), headline = $('#headline'), play = $('#play');

  function draw() {
    const step = Number(slider.value);
    $$('.bay', main).forEach(el => {
      const r = readingAt(Number(el.dataset.city), step);
      if (!r) { $('[data-temp]', el).textContent = 'No reading'; return; }
      $('[data-temp]', el).textContent = `${num(r.temperatureC)} °C`;
      $('.airline', el).style.bottom = `${y(r.temperatureC)}%`;
      $('.air', el).style.height = `${y(r.temperatureC)}%`;
    });
    const hit = { crit: [], warn: [] };
    for (const v of view) {
      const s = stand(v, step);
      if (!s) continue;
      const level = s.level;
      if (level !== 'ok') hit[level].push({ v, s });
      $(`[data-room="${v.room.id}"]`, main).dataset.level = level;
      const f = $(`[data-foot="${v.room.id}"]`, main);
      f.dataset.level = level;
      $('[data-spare]', f).textContent = s.spare <= 0
        ? `${num(-s.spare)}° past its ${s.side === 'hot' ? 'heat' : 'cold'} limit`
        : `${num(s.spare)}° to spare`;
    }
    const at = readingAt(0, step);
    const isNow = step === 0;
    clock.textContent = !at ? '' : isNow ? 'Now' : `${when(at.validAtUtc, zone)}, in ${step} h`;
    slider.setAttribute('aria-valuetext', clock.textContent);
    headline.textContent = headlineFor(hit, isNow, step).replaceAll('-', '\u2011');   // room codes never break across lines
  }

  function headlineFor(hit, isNow, step) {
    const lead = isNow ? '' : `In ${step} hour${step === 1 ? '' : 's'}, `;
    const names = list => list.length <= 2 ? list.map(h => h.v.room.code).join(' and ') : `${list.length} rooms`;
    if (hit.crit.length) return `${lead}${names(hit.crit)} ${hit.crit.length === 1 ? 'is' : 'are'} past the limit.`;
    if (hit.warn.length) return `${lead}${names(hit.warn)} ${hit.warn.length === 1 ? 'is' : 'are'} close to the limit.`;
    if (isNow) {
      const first = Array.from({ length: steps }, (_, s) => s).find(s => worstAt(s) === 'crit');
      if (first) {
        const room = view.find(v => stand(v, first)?.level === 'crit').room.code;
        return `Safe now. ${room} goes past its limit in ${first} hour${first === 1 ? '' : 's'}.`;
      }
    }
    const count = active.length === 1 ? 'the room is' : active.length === 2 ? 'both rooms are' : `all ${active.length} rooms are`;
    if (!active.length) return 'No rooms are active.';
    return lead ? `${lead}${count} within limits.` : `${count[0].toUpperCase()}${count.slice(1)} within limits.`;
  }

  let timer = null;
  const stop = () => { clearInterval(timer); timer = null; play.textContent = 'Play forecast'; play.setAttribute('aria-pressed', 'false'); };
  play.onclick = () => {
    if (timer) return stop();
    if (Number(slider.value) >= steps - 1) slider.value = 0;
    play.textContent = 'Pause'; play.setAttribute('aria-pressed', 'true');
    timer = setInterval(() => {
      slider.value = Number(slider.value) + 1;
      draw();
      if (Number(slider.value) >= steps - 1) stop();
    }, 260);
  };
  slider.oninput = () => { stop(); draw(); };
  draw();

  // A live refresh must not pull the wall away from someone who is reading the forecast.
  return { dispose: stop, busy: () => timer !== null || Number(slider.value) > 0 };
}

const feedText = f => !f.lastSuccessAtUtc ? 'No weather received yet'
  : f.status === 'Fresh' ? `Weather checked ${ago(f.lastSuccessAtUtc)}` : `Last check failed, data from ${ago(f.lastSuccessAtUtc)}`;

const range2 = (a, b) => `${num(a)} to ${num(b)} °C`;

export const alertLine = a => html`
  <li>
    <a href="#/alerts/${a.id}" class="alert-line ${a.severity === 'Critical' ? 'crit' : 'warn'}">
      <strong>${a.roomCode ?? a.locationName}</strong>
      <span>${summary(a)}</span>
      <small>${a.severity}, ${a.state.toLowerCase()}, ${ago(a.raisedAtUtc)}</small>
    </a>
  </li>`;

/** One short line from the alert's own numbers; the full message is on the alert page. */
export function summary(a) {
  if (a.metric === 'DataFreshness') return `No recent weather for ${a.locationName}`;
  const unit = a.metric === 'Temperature' ? ' °C' : '%';
  const what = a.metric === 'Temperature' ? (a.direction === 'High' ? 'heat' : 'cold') : (a.direction === 'High' ? 'damp air' : 'dry air');
  const peak = num(a.peakValue ?? a.triggerValue);
  return a.basis === 'Forecast'
    ? `${peak}${unit} ${what} forecast for ${a.locationName}`
    : `${peak}${unit} ${what} measured in ${a.locationName}`;
}
