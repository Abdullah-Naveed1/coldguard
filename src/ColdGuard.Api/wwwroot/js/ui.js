// Small helpers shared by every page: safe HTML, formatting, dialogs, messages.

const ENTITIES = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' };
class Safe { constructor(s) { this.s = s; } toString() { return this.s; } }
const render = v => v instanceof Safe ? v.s
  : Array.isArray(v) ? v.map(render).join('')
  : v === null || v === undefined || v === false ? ''
  : String(v).replace(/[&<>"']/g, c => ENTITIES[c]);

/** Template tag: every value is escaped unless it was itself built with html`...`. */
export const html = (parts, ...values) =>
  new Safe(parts.reduce((out, p, i) => out + p + (i < values.length ? render(values[i]) : ''), ''));

export const $ = (selector, root = document) => root.querySelector(selector);
export const $$ = (selector, root = document) => [...root.querySelectorAll(selector)];

const minus = s => s.replace('-', '\u2212');
export const num = (v, digits = 1) =>
  minus((Number(v) || 0).toLocaleString('en', { maximumFractionDigits: digits }));
export const deg = v => `${num(v)}°`;
export const range = (a, b, unit) => `${num(a)} to ${num(b)} ${unit}`;

export const when = (utc, timeZone, options = { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }) =>
  new Intl.DateTimeFormat('en-GB', { ...options, timeZone }).format(new Date(utc));

export function ago(utc) {
  const min = Math.round((Date.now() - new Date(utc)) / 60000);
  if (min < 1) return 'just now';
  if (min < 60) return `${min} min ago`;
  if (min < 48 * 60) return `${Math.round(min / 60)} h ago`;
  return `${Math.round(min / 1440)} days ago`;
}

export function toast(message, kind = 'info', href) {
  const el = document.createElement(href ? 'a' : 'div');
  el.className = `toast ${kind}`;
  if (href) el.href = href;
  el.textContent = message;
  $('#toasts').append(el);
  setTimeout(() => el.remove(), kind === 'info' ? 5000 : 9000);
}

/**
 * Opens a form in the page dialog. `submit` receives the form fields; if it throws,
 * the message is shown inside the dialog and nothing typed is lost.
 */
export function openForm({ title, body, action, submit }) {
  const dialog = $('#dialog');
  dialog.innerHTML = html`
    <form method="dialog">
      <h2>${title}</h2>
      ${body}
      <p class="form-error" role="alert" hidden></p>
      <div class="actions">
        <button class="primary" type="submit">${action}</button>
        <button type="button" data-close>Cancel</button>
      </div>
    </form>`;
  $('[data-close]', dialog).onclick = () => dialog.close();
  $('form', dialog).onsubmit = async e => {
    e.preventDefault();
    const button = $('.primary', dialog);
    button.disabled = true;
    try {
      await submit(Object.fromEntries(new FormData(e.target)));
      dialog.close();
    } catch (err) {
      const p = $('.form-error', dialog);
      p.textContent = err.message;
      p.hidden = false;
    } finally { button.disabled = false; }
  };
  dialog.showModal();
}
