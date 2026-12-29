// Create (with a replay of the same Idempotency-Key), read, cancel. Also reads one cached clinic route.
import http from 'k6/http';
import exec from 'k6/execution';
import { check, sleep } from 'k6';
import {
  BASE_URL, CLINIC_ID, bookingBody, headers, markPhase, ok, patientToken, scenarios, slot, summary, thresholds,
  trendStats, vus,
} from './lib.js';

export { quiet } from './lib.js';

const SCRIPT = 2;
const load = vus(10, 50);

export const options = {
  scenarios: scenarios((phase) => ({ executor: 'constant-vus', vus: load[phase], exec: 'lifecycle' })),
  summaryTrendStats: trendStats,
  thresholds: thresholds({
    'http_req_duration{kind:cached}': ['p(95)<10'],
    'http_req_duration{kind:write}': ['max>=0'],
    'http_req_duration{kind:read}': ['max>=0'],
    'http_req_duration{kind:login}': ['max>=0'],
  }),
};

const params = (token, kind, name, extra) => ({ headers: headers(SCRIPT, token, extra), tags: { kind, name } });

let n = 0;

export function lifecycle() {
  markPhase();
  const token = patientToken(SCRIPT);
  if (!token) {
    return;
  }

  ok(http.get(`${BASE_URL}/api/Clinic/${CLINIC_ID}`, params(null, 'cached', 'clinic')), 'cached read 200');

  const body = bookingBody(slot(SCRIPT, n++));
  const key = { 'Idempotency-Key': `lifecycle-${exec.vu.idInTest}-${n}-${Date.now()}` };
  const created = http.post(`${BASE_URL}/api/Booking`, body, params(token, 'write', 'create', key));
  if (!ok(created, 'create 200')) {
    sleep(1);
    return;
  }
  const id = created.json('id');

  const replay = http.post(`${BASE_URL}/api/Booking`, body, params(token, 'write', 'replay', key));
  ok(replay, 'replay 200');
  check(replay, { 'replay returns the same booking': (r) => r.status === 200 && r.json('id') === id });

  ok(http.get(`${BASE_URL}/api/Booking/${id}`, params(token, 'read', 'get booking')), 'read 200');
  ok(http.del(`${BASE_URL}/api/Booking/${id}`, null, params(token, 'write', 'cancel')), 'cancel 204', 204);
  sleep(1);
}

export const handleSummary = (data) => summary('booking-lifecycle', data);
