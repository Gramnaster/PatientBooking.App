// Fixed-rate reads: the cached clinic catalog (threshold) and the uncached staff board (recorded only).
import http from 'k6/http';
import {
  BASE_URL, CLINIC_ID, employeeToken, headers, markPhase, ok, rates, scenarios, summary, thresholds, trendStats,
} from './lib.js';

export { quiet } from './lib.js';

const SCRIPT = 1;
const rate = rates(200, 600);

export const options = {
  scenarios: scenarios((phase) => ({
    executor: 'constant-arrival-rate',
    rate: rate[phase],
    timeUnit: '1s',
    preAllocatedVUs: phase === 'burst' ? 100 : 30,
    maxVUs: 200,
    exec: 'read',
  })),
  summaryTrendStats: trendStats,
  thresholds: thresholds({
    'http_req_duration{kind:cached}': ['p(95)<10'],
    'http_req_duration{kind:board}': ['max>=0'],
  }),
};

const cached = ['/api/Clinic', `/api/Clinic/${CLINIC_ID}`, `/api/Clinic/${CLINIC_ID}/operating-hours`];

function get(path, kind, token) {
  return http.get(`${BASE_URL}${path}`, { headers: headers(SCRIPT, token), tags: { kind, name: kind } });
}

// Warms the cache so the first misses do not sit in the measured window.
export function setup() {
  for (const path of cached) {
    ok(get(path, 'warmup'), 'warmup 200');
  }
}

let n = 0;

export function read() {
  markPhase();
  if (++n % 10 === 0) {
    const token = employeeToken(SCRIPT);
    if (token) {
      const date = new Date().toISOString().slice(0, 10);
      ok(get(`/api/clinic/${CLINIC_ID}/board?date=${date}`, 'board', token), 'board 200');
    }
    return;
  }
  ok(get(cached[n % cached.length], 'cached'), 'cached read 200');
}

export const handleSummary = (data) => summary('clinic-reads', data);
