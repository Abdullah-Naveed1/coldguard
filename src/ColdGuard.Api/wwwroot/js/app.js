// Start-up, sign-in, navigation and live updates.

import { api, session } from './api.js';
import { alertsPage } from './alerts.js';
import { boardPage } from './board.js';
import { drillPage } from './drill.js';
import { roomPage } from './room.js';
import { rulesPage } from './rules.js';
import { $, $$, html, toast } from './ui.js';

const main = $('#main'), topbar = $('#topbar');
const POLL_MS = 10_000;
let page = null, turn = 0, cursor = null, poller = null;

const can = role => ({
  isAdmin: role === 'Administrator',
  isManager: role === 'Administrator' || role === 'RegionalManager',
  isStaff: role !== 'Integration'
});
const ROLES = { Administrator: 'Administrator', RegionalManager: 'Regional manager', RoomOperator: 'Room operator', Integration: 'Read-only system account' };

async function show({ quiet = false } = {}) {
  const s = session.get();
  if (!s) return signIn();
  const rights = can(s.user.role);
  const [, name = '', id] = location.hash.split('/');
  const routes = {
    '': rights.isStaff ? boardPage : alertsPage,
    rooms: rights.isStaff && id ? roomPage : null,
    alerts: alertsPage, rules: rulesPage, drill: rights.isAdmin ? drillPage : null
  };
  const mine = ++turn;
  page?.dispose?.();
  page = null;
  bar(s.user, rights, name);
  const draw = routes[name];
  if (!draw) { main.innerHTML = html`<h1>There is no page here.</h1><p><a href="#/">Go to the start page</a></p>`; return; }
  if (!quiet) { main.setAttribute('aria-busy', 'true'); }

  // Pages draw into a detached box first, so a slow answer never overwrites a newer page.
  const scroll = scrollY;
  try {
    const result = await draw(gate(mine), { ...rights, user: s.user, id: id ? Number(id) : undefined, reload: () => show({ quiet: true }) });
    if (mine === turn) page = result ?? null;
    if (mine === turn && quiet) scrollTo(0, scroll); else if (mine === turn) scrollTo(0, 0);
  } catch (err) {
    if (mine !== turn || err === STALE || !session.get()) return;
    main.innerHTML = html`<h1>This page could not be loaded.</h1><p>${err.message}</p><button id="again">Try again</button>`;
    $('#again').onclick = () => show();
  } finally { if (mine === turn) main.removeAttribute('aria-busy'); }
}

const STALE = new Error('A newer page is already open.');
/** The page element, but writing to it stops if the person has already moved on. */
const gate = mine => new Proxy(main, {
  get: (t, k) => typeof t[k] === 'function' ? t[k].bind(t) : t[k],
  set(t, k, v) { if (mine !== turn) throw STALE; t[k] = v; return true; }
});

function bar(user, rights, name) {
  const links = [
    rights.isStaff && ['', 'Rooms'], ['alerts', 'Alerts'], ['rules', 'Rules'], rights.isAdmin && ['drill', 'Drill']
  ].filter(Boolean);
  const here = name === 'rooms' ? '' : name;
  topbar.hidden = false;
  topbar.innerHTML = html`
    <a class="brand" href="#/">ColdGuard</a>
    <nav aria-label="Pages">${links.map(([href, text]) => html`<a href="#/${href}" ${here === href ? html`aria-current="page"` : ''}>${text}</a>`)}</nav>
    <p class="who">${user.displayName}<small>${ROLES[user.role]}</small></p>
    <button id="out">Sign out</button>`;
  $('#out').onclick = () => { session.clear(); stopLive(); location.hash = '#/'; show(); };
}

function signIn(message = '') {
  turn++;
  page?.dispose?.(); page = null;
  stopLive();
  $('#dialog').close();
  topbar.hidden = true;
  main.innerHTML = html`
    <div class="door">
      <div class="door-wall" aria-hidden="true"><i class="heat"></i><i class="foam"></i><i class="core"></i><i class="foam"></i></div>
      <form class="door-form">
        <h1>ColdGuard</h1>
        <p class="lede">Knows how much heat your cold rooms can take, and warns you before the weather gets there.</p>
        <label>Username<input name="username" autocomplete="username" autocapitalize="none" spellcheck="false" required autofocus></label>
        <label>Password<input name="password" type="password" autocomplete="current-password" required></label>
        <p class="form-error" role="alert" ${message ? '' : 'hidden'}>${message}</p>
        <button class="primary">Sign in</button>
      </form>
    </div>`;
  main.removeAttribute('aria-busy');
  $('form', main).onsubmit = async e => {
    e.preventDefault();
    const f = e.target, button = $('button', f), error = $('.form-error', f);
    button.disabled = true;
    try {
      session.set(await api.login(f.username.value.trim(), f.password.value));
      startLive();
      show();
    } catch (err) {
      error.textContent = err.message;
      error.hidden = false;
      button.disabled = false;
    }
  };
}

// ---------- Live updates: the same change feed that other systems use ----------

const newsLine = e => {
  if (e.metric === 'DataFreshness') return `${e.severity}: weather data has stopped arriving.`;
  const cause = e.metric === 'Temperature' ? (e.direction === 'High' ? 'heat' : 'cold') : (e.direction === 'High' ? 'damp air' : 'dry air');
  return `${e.severity}: ${e.roomCode} is at risk from outside ${cause}. Open the alert`;
};

async function poll() {
  if (document.hidden || !session.get()) return;
  try {
    if (cursor === null) {                         // skip history: only what happens from now on is news
      let feed = { nextCursor: 0, hasMore: true };
      while (feed.hasMore) feed = await api.events(feed.nextCursor);
      cursor = feed.nextCursor;
      return;
    }
    const feed = await api.events(cursor);
    if (!feed.items.length) return;
    cursor = feed.nextCursor;
    const news = feed.items.filter(e => ['Raised', 'Escalated', 'Reopened'].includes(e.eventType));
    for (const e of news.slice(-3)) toast(newsLine(e), e.severity === 'Critical' ? 'crit' : 'warn', `#/alerts/${e.alertId}`);
    const typing = $('#dialog').open || main.contains(document.activeElement) && document.activeElement.matches('input, select, textarea');
    if (!typing && !page?.busy?.() && !location.hash.startsWith('#/drill')) show({ quiet: true });
  } catch { /* the next poll tries again */ }
}
function startLive() { stopLive(); cursor = null; poll(); poller = setInterval(poll, POLL_MS); }
function stopLive() { clearInterval(poller); poller = null; }

addEventListener('hashchange', () => show());
addEventListener('session-ended', () => { session.clear(); signIn('Your session has ended. Sign in again.'); });

if (session.get()) startLive();
show();
