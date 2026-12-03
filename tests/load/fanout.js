// Live fan-out, optionally with order load.
//   Fan-out:            k6 run fanout.js                       (2,000 connections x 30 symbols, 15 min)
//   Market open:        k6 run -e ORDERS=1 fanout.js           (orders from 200 users during the fan-out)
//   Orders baseline:    k6 run -e FANOUT=0 -e ORDERS=1 fanout.js
import { check } from 'k6';
import { Counter, Trend } from 'k6/metrics';
import exec from 'k6/execution';
import { instruments, openHub, rng, signInUsers, userGet, userPost, zipfPick } from './lib.js';

const CONNECTIONS = Number(__ENV.CONNECTIONS || 2000);
const SYMBOLS_PER_CONNECTION = Number(__ENV.SYMBOLS || 30);
const USERS = Number(__ENV.USERS || 200);
const RAMP_S = Number(__ENV.RAMP_S || 120);
const HOLD_S = Number(__ENV.HOLD_S || 900);
const AGE_SAMPLE_EVERY = 10;
// Several sockets share one VU (one JS runtime) and counts go to k6 in batches: 2,000 separate VUs that each
// reported every message saturated the load generator before the API (load-results.md, run 1 and 2).
const SOCKETS_PER_VU = Number(__ENV.SOCKETS_PER_VU || 10);
const COUNT_FLUSH_MS = 5000;
const FANOUT = __ENV.FANOUT !== '0';
const ORDERS = __ENV.ORDERS === '1';
const ORDERS_PER_USER_PER_MIN = 10;
const ORDER_START_S = FANOUT ? RAMP_S + 180 : 0;
const ORDER_DURATION_S = Number(__ENV.ORDER_DURATION_S || 300);

const eventAge = new Trend('event_age_ms', true);
const quotes = new Counter('quotes_received');
const resyncs = new Counter('resyncs_received');
const subscribeFailures = new Counter('subscribe_failures');
const orderAccept = new Trend('order_accept_ms', true);

const scenarios = {};
if (FANOUT) {
  scenarios.fanout = {
    executor: 'per-vu-iterations',
    exec: 'fanout',
    vus: Math.ceil(CONNECTIONS / SOCKETS_PER_VU),
    iterations: 1,
    maxDuration: `${RAMP_S + HOLD_S + 120}s`,
  };
}
if (ORDERS) {
  scenarios.orders = {
    executor: 'constant-arrival-rate',
    exec: 'placeOrder',
    rate: USERS * ORDERS_PER_USER_PER_MIN,
    timeUnit: '1m',
    duration: `${ORDER_DURATION_S}s`,
    startTime: `${ORDER_START_S}s`,
    preAllocatedVUs: 50,
    maxVUs: 200,
  };
}

export const options = {
  insecureSkipTLSVerify: true,
  setupTimeout: '10m',
  scenarios,
  summaryTrendStats: ['avg', 'p(50)', 'p(95)', 'p(99)', 'max'],
};

export function setup() {
  const users = signInUsers(USERS);
  const catalogue = instruments(users[0]);
  const us = catalogue.filter((instrument) => instrument.market === 'US');
  const quoteResponse = userGet(users[0], `/api/quotes?ids=${us.map((i) => i.id).join(',')}`, 'quotes');
  const priced = quoteResponse.json().filter((quote) => Number(quote.last || quote.bid) > 0);
  const top10 = topShare(catalogue.length);
  console.log(`catalogue ${catalogue.length} instruments; top-10 share of subscriptions ${(top10 * 100).toFixed(1)}%`);
  return {
    users,
    ids: catalogue.map((instrument) => instrument.id),
    orderTargets: priced.map((quote) => ({
      instrumentId: quote.instrumentId,
      limitPrice: (Math.floor(Number(quote.last || quote.bid) * 50) / 100).toFixed(2),
    })),
    startedAt: Date.now(),
  };
}

function topShare(size) {
  let top = 0;
  for (let connection = 1; connection <= CONNECTIONS; connection++) {
    top += zipfPick(size, SYMBOLS_PER_CONNECTION, rng(connection)).filter((index) => index < 10).length;
  }
  return top / (CONNECTIONS * SYMBOLS_PER_CONNECTION);
}

export function fanout(data) {
  const first = (exec.vu.idInTest - 1) * SOCKETS_PER_VU;
  const last = Math.min(first + SOCKETS_PER_VU, CONNECTIONS);
  const closeAt = data.startedAt + (RAMP_S + HOLD_S) * 1000;
  let received = 0;
  let open = last - first;
  const flush = setInterval(() => {
    quotes.add(received);
    received = 0;
  }, COUNT_FLUSH_MS);
  const closed = () => {
    if (--open > 0) return;
    clearInterval(flush);
    quotes.add(received);
  };
  for (let connection = first; connection < last; connection++) {
    const startAt = data.startedAt + (connection * RAMP_S * 1000) / CONNECTIONS;
    setTimeout(() => {
      connect(data, connection, closeAt, closed, () => received++);
    }, Math.max(0, startAt - Date.now()));
  }
}

function connect(data, connection, closeAt, closed, count) {
  const user = data.users[connection % data.users.length];
  const symbols = zipfPick(data.ids.length, SYMBOLS_PER_CONNECTION, rng(connection + 1)).map((index) => data.ids[index]);
  let seen = 0;
  openHub(user, {
    onReady: async (hub) => {
      for (const id of symbols) {
        await hub.invoke('Subscribe', [id, ['quote'], null]).catch(() => subscribeFailures.add(1));
      }
      setTimeout(() => hub.close(), Math.max(0, closeAt - Date.now()));
    },
    onInvocation: (target, frame) => {
      if (target === 'quote') {
        count();
        if (++seen % AGE_SAMPLE_EVERY === 0) {
          const asOf = JSON.parse(frame).arguments[0].asOf;
          if (asOf) eventAge.add(Date.now() - asOf);
        }
      } else if (target === 'resync') {
        resyncs.add(1);
      }
    },
    onClose: closed,
  });
}

export function placeOrder(data) {
  const index = exec.scenario.iterationInTest % data.users.length;
  const user = data.users[index];
  const target = data.orderTargets[exec.scenario.iterationInTest % data.orderTargets.length];
  const response = userPost(
    user,
    '/api/paper/orders',
    { instrumentId: target.instrumentId, side: 'buy', type: 'limit', tif: 'day', quantity: 1, limitPrice: target.limitPrice },
    { 'Idempotency-Key': crypto.randomUUID() },
    'place-order',
  );
  orderAccept.add(response.timings.duration);
  check(response, { 'order accepted (201)': (r) => r.status === 201 });
}
