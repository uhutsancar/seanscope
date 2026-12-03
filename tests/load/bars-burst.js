// 500 users open 4 charts each within 10 seconds.
import http from 'k6/http';
import { check, sleep } from 'k6';
import exec from 'k6/execution';
import { API, cookieHeader, instruments, rng, signInUsers, zipfPick } from './lib.js';

const USERS = Number(__ENV.USERS || 500);
const CHARTS_PER_USER = 4;
const WINDOW_S = 10;
const PAGE_LIMIT = 300;
const INTERVALS = ['1m', '5m', '15m', '1h', '1d'];

export const options = {
  insecureSkipTLSVerify: true,
  setupTimeout: '15m',
  scenarios: {
    burst: { executor: 'per-vu-iterations', vus: USERS, iterations: 1, maxDuration: '3m' },
  },
  summaryTrendStats: ['avg', 'p(50)', 'p(95)', 'p(99)', 'max'],
};

export function setup() {
  const users = signInUsers(USERS);
  return { users, ids: instruments(users[0]).map((instrument) => instrument.id), startAt: Date.now() + 5000 };
}

export default function (data) {
  const vu = exec.vu.idInTest;
  const random = rng(vu);
  sleep(Math.max(0, data.startAt - Date.now()) / 1000 + random() * WINDOW_S);
  const user = data.users[vu - 1];
  const charts = zipfPick(data.ids.length, CHARTS_PER_USER, random).map((index) => ({
    method: 'GET',
    url: `${API}/api/bars?instrumentId=${data.ids[index]}&interval=${INTERVALS[Math.floor(random() * INTERVALS.length)]}&limit=${PAGE_LIMIT}`,
    params: { jar: new http.CookieJar(), headers: { Cookie: cookieHeader(user), 'Accept-Encoding': 'br, gzip' }, tags: { name: 'bars' } },
  }));
  for (const response of http.batch(charts)) {
    check(response, { 'bars 200': (r) => r.status === 200 });
  }
}
