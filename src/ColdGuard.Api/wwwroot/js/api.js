// Talks to the ColdGuard API. Everything on screen comes through this file.

const KEY = 'coldguard.session';

export const session = {
  get() {
    try {
      const s = JSON.parse(sessionStorage.getItem(KEY));
      return s && new Date(s.expiresAtUtc) > new Date() ? s : null;
    } catch { return null; }
  },
  set(value) { sessionStorage.setItem(KEY, JSON.stringify(value)); },
  clear() { sessionStorage.removeItem(KEY); }
};

export class ApiError extends Error {
  constructor(status, message) { super(message); this.status = status; }
}

/** Turns an RFC 7807 problem response into one readable sentence. */
function describe(problem, status) {
  if (problem?.errors) return Object.values(problem.errors).flat().join(' ');
  if (problem?.detail) return problem.detail;
  if (status === 401) return 'Your session has ended. Sign in again.';
  if (status === 403) return 'Your role does not allow this.';
  if (status === 429) return 'Too many attempts. Wait one minute, then try again.';
  return `The server answered with an error (${status}).`;
}

async function request(method, path, body) {
  const headers = {};
  const s = session.get();
  if (s) headers.Authorization = `Bearer ${s.accessToken}`;
  if (body !== undefined) headers['Content-Type'] = 'application/json';

  let res;
  try {
    res = await fetch(path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  } catch {
    throw new ApiError(0, 'Cannot reach the server. Check that the API is running.');
  }
  if (res.status === 204) return null;

  const text = await res.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { /* not JSON */ }

  if (!res.ok) {
    if (res.status === 401 && !path.endsWith('/login')) window.dispatchEvent(new Event('session-ended'));
    throw new ApiError(res.status, describe(data, res.status));
  }
  return data;
}

const get = path => request('GET', path);
const query = params => {
  const q = new URLSearchParams(Object.entries(params).filter(([, v]) => v !== undefined && v !== null && v !== ''));
  return q.size ? `?${q}` : '';
};

export const api = {
  login: (username, password) => request('POST', '/api/auth/login', { username, password }),

  locations: () => get('/api/locations'),
  rooms: () => get('/api/rooms'),
  room: id => get(`/api/rooms/${id}`),
  stock: id => get(`/api/rooms/${id}/stock`),
  movements: id => get(`/api/rooms/${id}/stock-movements?pageSize=12`),
  requirements: id => get(`/api/rooms/${id}/requirements`),
  products: () => get('/api/products'),
  recordMovement: (id, body) => request('POST', `/api/rooms/${id}/stock-movements`, body),
  changeStatus: (id, body) => request('PUT', `/api/rooms/${id}/status`, body),
  addRequirement: (id, body) => request('POST', `/api/rooms/${id}/requirements`, body),

  /** Only the newest forecast run: the API also returns every older revision. */
  async forecast(locationId) {
    const { items } = await get(`/api/locations/${locationId}/weather?kind=Forecast&pageSize=100`);
    return items.filter(r => r.fetchedAtUtc === items[0].fetchedAtUtc)
      .sort((a, b) => a.validAtUtc.localeCompare(b.validAtUtc));
  },
  async observations(locationId, sinceUtc) {
    const { items } = await get(`/api/locations/${locationId}/weather${query({ kind: 'Observation', fromUtc: sinceUtc, pageSize: 300 })}`);
    return items.sort((a, b) => a.validAtUtc.localeCompare(b.validAtUtc));
  },

  alerts: filter => get(`/api/alerts${query(filter)}`),
  alertAudit: id => get(`/api/alerts/${id}/audit`),
  acknowledge: (id, note) => request('POST', `/api/alerts/${id}/acknowledge`, { note: note || null }),
  resolve: (id, note) => request('POST', `/api/alerts/${id}/resolve`, { note: note || null }),
  events: after => get(`/api/alerts/events?after=${after}&limit=500`),
  accuracy: () => get('/api/alerts/forecast-accuracy'),

  rules: () => get('/api/alert-rules'),
  updateRule: (id, body) => request('PUT', `/api/alert-rules/${id}`, body),

  runCycle: () => request('POST', '/api/admin/weather-cycle'),
  setOverride: body => request('POST', '/api/admin/simulator/overrides', body),
  clearOverrides: () => request('DELETE', '/api/admin/simulator/overrides'),
  setFailure: mode => request('PUT', '/api/admin/simulator/failure', { mode })
};
