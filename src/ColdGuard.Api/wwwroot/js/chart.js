// One line chart: outside air over time, against the two limits of a room.

import { html, num, when, $ } from './ui.js';

const W = 720, H = 250, L = 52, R = 12, T = 14, B = 28;

export function chart({ readings, key, high, low, unit, zone, label }) {
  if (readings.length < 2) return html`<p class="empty">There is not enough weather data to draw yet.</p>`;
  const values = readings.map(r => r[key]);
  const pad = unit === '%' ? 5 : 4;
  let max = Math.max(...values, high) + pad, min = Math.min(...values) - pad;
  if (low > min - 25) min = Math.min(min, low - pad);           // a limit far below stays off the chart
  if (unit === '%') { max = Math.min(max, 105); min = Math.max(min, -5); }

  const t0 = +new Date(readings[0].validAtUtc), t1 = +new Date(readings.at(-1).validAtUtc);
  const x = utc => L + (+new Date(utc) - t0) / (t1 - t0) * (W - L - R);
  const y = v => T + (max - v) / (max - min) * (H - T - B);
  const path = list => list.map((r, i) => `${i ? 'L' : 'M'}${x(r.validAtUtc).toFixed(1)} ${y(r[key]).toFixed(1)}`).join('');

  const seen = readings.filter(r => r.kind === 'Observation');
  const ahead = readings.filter(r => r.kind === 'Forecast');
  const bridge = seen.length ? [seen.at(-1), ...ahead] : ahead;
  const step = (max - min) > 50 ? 20 : 10;
  const ticks = [];
  for (let v = Math.ceil(min / step) * step; v <= max; v += step) ticks.push(v);
  const days = readings.filter((r, i) => i && when(r.validAtUtc, zone, { day: 'numeric' }) !== when(readings[i - 1].validAtUtc, zone, { day: 'numeric' }));

  return html`
    <figure class="chart" data-key="${key}">
      <svg viewBox="0 0 ${W} ${H}" role="img" aria-label="${label}">
        <rect class="past-limit" x="${L}" y="${T}" width="${W - L - R}" height="${Math.max(0, y(high) - T)}"/>
        ${low >= min && html`<rect class="past-limit" x="${L}" y="${y(low)}" width="${W - L - R}" height="${Math.max(0, H - B - y(low))}"/>`}
        ${ticks.map(v => html`<line class="grid" x1="${L}" x2="${W - R}" y1="${y(v)}" y2="${y(v)}"/><text x="${L - 8}" y="${y(v) + 4}" text-anchor="end">${num(v)}</text>`)}
        ${days.map(d => html`<line class="grid" x1="${x(d.validAtUtc)}" x2="${x(d.validAtUtc)}" y1="${T}" y2="${H - B}"/>
          ${x(d.validAtUtc) < W - 60 && html`<text x="${x(d.validAtUtc) + 4}" y="${H - 9}">${when(d.validAtUtc, zone, { weekday: 'short', day: 'numeric' })}</text>`}`)}
        <line class="edge" x1="${L}" x2="${W - R}" y1="${y(high)}" y2="${y(high)}"/>
        <text class="edge-text" x="${W - R - 4}" y="${y(high) + 15}" text-anchor="end">Upper limit ${num(high)}${unit === '%' ? '%' : ' °C'}</text>
        ${low >= min && html`<line class="edge" x1="${L}" x2="${W - R}" y1="${y(low)}" y2="${y(low)}"/>
          <text class="edge-text" x="${W - R - 4}" y="${y(low) - 6}" text-anchor="end">Lower limit ${num(low)}${unit === '%' ? '%' : ' °C'}</text>`}
        <path class="ahead" d="${path(bridge)}"/>
        ${seen.length > 1 && html`<path class="seen" d="${path(seen)}"/>`}
        ${seen.length > 0 && html`<circle class="now-dot" cx="${x(seen.at(-1).validAtUtc)}" cy="${y(seen.at(-1)[key])}" r="4.5"/>`}
        <g class="cursor" visibility="hidden"><line y1="${T}" y2="${H - B}"/><circle r="4.5"/></g>
      </svg>
      <figcaption>Point at the chart to read a value.</figcaption>
    </figure>`;

}

/** Pointer readout for a chart already on the page. */
export function bindChart(root, readings, key, unit, zone) {
  const fig = $(`.chart[data-key="${key}"]`, root);
  if (!fig) return;
  const svg = $('svg', fig), cursor = $('.cursor', fig), caption = $('figcaption', fig);
  const t0 = +new Date(readings[0].validAtUtc), t1 = +new Date(readings.at(-1).validAtUtc);
  svg.onpointermove = e => {
    const box = svg.getBoundingClientRect();
    const px = (e.clientX - box.left) / box.width * W;
    const t = t0 + (px - L) / (W - L - R) * (t1 - t0);
    const near = readings.reduce((a, b) => Math.abs(+new Date(b.validAtUtc) - t) < Math.abs(+new Date(a.validAtUtc) - t) ? b : a);
    const cx = L + (+new Date(near.validAtUtc) - t0) / (t1 - t0) * (W - L - R);
    cursor.setAttribute('visibility', 'visible');
    const line = $('line', cursor);
    line.setAttribute('x1', cx); line.setAttribute('x2', cx);
    const d = $('.ahead', svg), dot = $('circle', cursor);
    // Read the height back from the drawn line so the dot always sits on it.
    dot.setAttribute('cx', cx);
    dot.setAttribute('cy', heightAt(near.kind === 'Observation' ? $('.seen', svg) ?? d : d, cx));
    caption.textContent = `${when(near.validAtUtc, zone)}: ${num(near[key])}${unit === '%' ? '%' : ' °C'} ${near.kind === 'Observation' ? 'measured' : 'forecast'}`;
  };
  svg.onpointerleave = () => cursor.setAttribute('visibility', 'hidden');
}

function heightAt(path, cx) {
  const points = path.getAttribute('d').slice(1).split('L').map(p => p.split(' ').map(Number));
  return points.reduce((a, b) => Math.abs(b[0] - cx) < Math.abs(a[0] - cx) ? b : a)[1];
}
