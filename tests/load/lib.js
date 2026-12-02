// Shared helpers for the plan-07 k6 scenarios. Synthetic mode only: every request goes to the local stack.
// Cookies travel in an explicit Cookie header: the API marks them Secure, and behind the nginx container the
// hop is plain HTTP, where a cookie jar would withhold them.
import http from 'k6/http';
import { fail } from 'k6';
import { WebSocket } from 'k6/websockets';

export const API = __ENV.API_URL || 'https://host.docker.internal:5081';
const HUB = `${API.replace(/^http/, 'ws')}/hubs/market`;
const RECORD_SEPARATOR = '\x1e';
const PING_INTERVAL_MS = 15000;

// Load-test users live in the local database as load-<n>@example.test. The password comes from the environment
// so that no credential is written into the repository.
function password() {
  return __ENV.LOAD_PASSWORD || fail('LOAD_PASSWORD is not set');
}

function keep(cookies, response) {
  for (const name of Object.keys(response.cookies)) cookies[name] = response.cookies[name][0].value;
}

function header(cookies) {
  return Object.keys(cookies)
    .map((name) => `${name}=${cookies[name]}`)
    .join('; ');
}

/** Request parameters that carry only the given cookies (a fresh jar keeps k6's own jar out of the way). */
function params(cookies, extra, name) {
  return { jar: new http.CookieJar(), headers: Object.assign({ Cookie: header(cookies) }, extra), tags: { name } };
}

function csrf(cookies) {
  const response = http.get(`${API}/api/auth/csrf`, params(cookies, {}, 'csrf'));
  if (response.status !== 200) fail(`csrf ${response.status}`);
  keep(cookies, response);
  return response.json('token');
}

function post(cookies, path, body) {
  const token = csrf(cookies);
  const response = http.post(`${API}${path}`, JSON.stringify(body), params(cookies, { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token }, path));
  keep(cookies, response);
  return response;
}

/** Signs in (or first registers) users 0..count-1 and returns each one's cookies and CSRF token. */
export function signInUsers(count) {
  const users = [];
  for (let n = 0; n < count; n++) {
    const cookies = {};
    const credentials = { email: `load-${n}@example.test`, password: password() };
    let response = post(cookies, '/api/auth/login', credentials);
    if (response.status === 401) response = post(cookies, '/api/auth/register', credentials);
    if (response.status !== 200 && response.status !== 201) fail(`sign-in ${n}: ${response.status} ${response.body}`);
    const token = csrf(cookies);
    users.push({ cookies, token });
  }
  return users;
}

export function cookieHeader(user) {
  return header(user.cookies);
}

/** GET as the user. */
export function userGet(user, path, name) {
  return http.get(`${API}${path}`, params(user.cookies, {}, name));
}

/** State-changing request as the user, with the CSRF token taken at sign-in. */
export function userPost(user, path, body, extraHeaders, name) {
  return http.post(
    `${API}${path}`,
    JSON.stringify(body),
    params(user.cookies, Object.assign({ 'Content-Type': 'application/json', 'X-CSRF-TOKEN': user.token }, extraHeaders), name),
  );
}

/** The whole catalogue (BIST and US), at most 50 per market as the search endpoint allows. */
export function instruments(user) {
  return ['BIST', 'US'].flatMap((market) => {
    const response = userGet(user, `/api/instruments?market=${market}&limit=50`, 'instruments');
    if (response.status !== 200) fail(`instruments ${response.status}`);
    return response.json();
  });
}

/** Deterministic PRNG so every run picks the same symbols per connection. */
export function rng(seed) {
  let state = seed >>> 0;
  return () => {
    state = (state + 0x6d2b79f5) >>> 0;
    let t = state;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/** count distinct indexes out of size, weighted 1/rank (Zipf, s = 1), without replacement. */
export function zipfPick(size, count, random) {
  const weights = Array.from({ length: size }, (_, rank) => 1 / (rank + 1));
  const picked = [];
  while (picked.length < count && picked.length < size) {
    const total = weights.reduce((sum, weight) => sum + weight, 0);
    let target = random() * total;
    let index = 0;
    while (target >= weights[index]) target -= weights[index++];
    picked.push(index);
    weights[index] = 0;
  }
  return picked;
}

/**
 * Opens a SignalR JSON-protocol connection to the market hub (WebSocket, negotiation skipped) and calls
 * onReady once the handshake is answered. onInvocation receives (target, rawFrame) for every server call.
 */
export function openHub(user, { onReady, onInvocation, onClose, onError }) {
  const socket = new WebSocket(HUB, null, { headers: { Cookie: cookieHeader(user) } });
  let handshaken = false;
  let invocationId = 0;
  const pending = {};
  const ping = setInterval(() => {
    if (socket.readyState === 1) socket.send(`{"type":6}${RECORD_SEPARATOR}`);
  }, PING_INTERVAL_MS);

  const hub = {
    socket,
    invoke(target, args) {
      const id = String(++invocationId);
      return new Promise((resolve, reject) => {
        pending[id] = { resolve, reject };
        socket.send(JSON.stringify({ type: 1, invocationId: id, target, arguments: args }) + RECORD_SEPARATOR);
      });
    },
    close() {
      clearInterval(ping);
      socket.close();
    },
  };

  socket.onopen = () => socket.send(JSON.stringify({ protocol: 'json', version: 1 }) + RECORD_SEPARATOR);
  socket.onmessage = (event) => {
    for (const frame of event.data.split(RECORD_SEPARATOR)) {
      if (!frame) continue;
      if (!handshaken) {
        handshaken = true;
        onReady(hub);
        continue;
      }
      if (frame.startsWith('{"type":1,')) {
        const target = frame.slice(frame.indexOf('"target":"') + 10, frame.indexOf('"', frame.indexOf('"target":"') + 10));
        onInvocation(target, frame);
      } else if (frame.startsWith('{"type":3,')) {
        const message = JSON.parse(frame);
        const waiter = pending[message.invocationId];
        delete pending[message.invocationId];
        if (waiter) (message.error ? waiter.reject(message.error) : waiter.resolve(message.result));
      }
    }
  };
  socket.onclose = () => {
    clearInterval(ping);
    if (onClose) onClose();
  };
  socket.onerror = (event) => {
    if (onError) onError(event);
  };
  return hub;
}
