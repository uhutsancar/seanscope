// plan-07 §3 scenario 4: every connection drops at the same instant and reconnects at once.
// Recovery for one client = from its drop until it is resubscribed and has its HTTP snapshot.
import { check } from 'k6';
import { Counter, Rate, Trend } from 'k6/metrics';
import exec from 'k6/execution';
import { instruments, openHub, rng, signInUsers, userGet, zipfPick } from './lib.js';

const CONNECTIONS = Number(__ENV.CONNECTIONS || 2000);
const SYMBOLS_PER_CONNECTION = Number(__ENV.SYMBOLS || 30);
const USERS = Number(__ENV.USERS || 200);
const RAMP_S = Number(__ENV.RAMP_S || 120);
const STEADY_S = 30;
const AFTER_S = 30;
const SOCKETS_PER_VU = Number(__ENV.SOCKETS_PER_VU || 10);

const recovery = new Trend('reconnect_recovery_ms', true);
const recovered = new Rate('reconnect_recovered');
const subscribeFailures = new Counter('subscribe_failures');

export const options = {
  insecureSkipTLSVerify: true,
  setupTimeout: '10m',
  scenarios: {
    storm: {
      executor: 'per-vu-iterations',
      vus: Math.ceil(CONNECTIONS / SOCKETS_PER_VU),
      iterations: 1,
      maxDuration: `${RAMP_S + STEADY_S + AFTER_S + 180}s`,
    },
  },
  summaryTrendStats: ['avg', 'p(50)', 'p(95)', 'p(99)', 'max'],
};

export function setup() {
  const users = signInUsers(USERS);
  const ids = instruments(users[0]).map((instrument) => instrument.id);
  const startedAt = Date.now();
  return { users, ids, startedAt, stormAt: startedAt + (RAMP_S + STEADY_S) * 1000 };
}

async function subscribeAll(hub, symbols) {
  for (const id of symbols) {
    await hub.invoke('Subscribe', [id, ['quote'], null]).catch(() => subscribeFailures.add(1));
  }
}

function reconnect(user, symbols) {
  const droppedAt = Date.now();
  openHub(user, {
    onReady: async (hub) => {
      await subscribeAll(hub, symbols);
      const snapshot = userGet(user, `/api/quotes?ids=${symbols.join(',')}`, 'snapshot');
      const ok = check(snapshot, { 'snapshot 200': (r) => r.status === 200 });
      recovered.add(ok);
      if (ok) recovery.add(Date.now() - droppedAt);
      setTimeout(() => hub.close(), AFTER_S * 1000);
    },
    onInvocation: () => {},
    onError: () => recovered.add(false),
  });
}

export default function (data) {
  const first = (exec.vu.idInTest - 1) * SOCKETS_PER_VU;
  for (let connection = first; connection < Math.min(first + SOCKETS_PER_VU, CONNECTIONS); connection++) {
    const startAt = data.startedAt + (connection * RAMP_S * 1000) / CONNECTIONS;
    setTimeout(() => {
      connectThenDrop(data, connection);
    }, Math.max(0, startAt - Date.now()));
  }
}

function connectThenDrop(data, connection) {
  const user = data.users[connection % data.users.length];
  const symbols = zipfPick(data.ids.length, SYMBOLS_PER_CONNECTION, rng(connection + 1)).map((index) => data.ids[index]);
  openHub(user, {
    onReady: async (hub) => {
      await subscribeAll(hub, symbols);
      setTimeout(() => {
        hub.close();
        reconnect(user, symbols);
      }, Math.max(0, data.stormAt - Date.now()));
    },
    onInvocation: () => {},
  });
}
