import http from 'k6/http';
import exec from 'k6/execution';
import { check, sleep } from 'k6';
import { Counter, Gauge } from 'k6/metrics';

export const BASE_URL = __ENV.BASE_URL || 'http://api:8080';
export const CLINIC_ID = Number(__ENV.CLINIC_ID || 1);
export const SMOKE = __ENV.SMOKE === '1';

const PATIENTS = Number(__ENV.PATIENTS || 120);
const EMPLOYEES = Number(__ENV.EMPLOYEES || 12);
const REQUESTS_PER_ADDRESS = 50; // the API allows 100 a minute per address
const TOKEN_LIFETIME_MS = 10 * 60 * 1000; // tokens expire after 15 minutes

export const serverErrors = new Counter('server_errors');
export const rateLimited = new Counter('rate_limited');
// run.py reads each gauge's minimum to slice its samples by phase.
const phases = {
  idle: new Gauge('phase_idle_ms'),
  steady: new Gauge('phase_steady_ms'),
  burst: new Gauge('phase_burst_ms'),
  drain: new Gauge('phase_drain_ms'),
};

const number = (name, smoke, full) => Number(__ENV[name] || (SMOKE ? smoke : full));

export const DURATIONS = {
  idle: number('DURATION_IDLE', 3, 30),
  steady: number('DURATION_STEADY', 9, 180),
  burst: number('DURATION_BURST', 5, 60),
  drain: number('DURATION_DRAIN', 3, 60),
};

export const vus = (steady, burst) => ({
  steady: number('VUS_STEADY', Math.min(steady, 4), steady),
  burst: number('VUS_BURST', Math.min(burst, 8), burst),
});

export const rates = (steady, burst) => ({
  steady: number('RATE_STEADY', Math.min(steady, 50), steady),
  burst: number('RATE_BURST', Math.min(burst, 150), burst),
});

// run.py passes this, and uses it to find the scheduled end of the burst.
const PHASE_GAP_S = Number(__ENV.PHASE_GAP_S);

// Four phases in sequence. load(phase) returns the executor settings for steady and burst.
export function scenarios(load) {
  const quiet = { executor: 'constant-vus', vus: 1, exec: 'quiet' };
  let start = 0;
  const result = {};
  for (const name of ['idle', 'steady', 'burst', 'drain']) {
    const busy = name === 'steady' || name === 'burst';
    result[name] = Object.assign(busy ? load(name) : Object.assign({}, quiet), {
      startTime: `${start}s`,
      gracefulStop: '5s',
      env: { PHASE: name },
    });
    if (result[name].executor !== 'per-vu-iterations') {
      result[name].duration = `${DURATIONS[name]}s`;
    }
    start += DURATIONS[name] + PHASE_GAP_S;
  }
  return result;
}

export function markPhase() {
  phases[__ENV.PHASE].add(Date.now());
}

export function quiet() {
  markPhase();
  sleep(1);
}

export function thresholds(extra) {
  return Object.assign(
    {
      server_errors: ['count==0'],
      rate_limited: ['count==0'],
      checks: ['rate>0.99'],
    },
    extra,
  );
}

let sent = 0;

// A distinct forwarded address per VU that moves on before the limiter's window can fill.
export function headers(script, token, extra) {
  const vu = exec.vu.idInTest;
  const bucket = Math.floor(sent++ / REQUESTS_PER_ADDRESS);
  const result = Object.assign(
    {
      'X-Forwarded-For': `${20 + script}.${vu % 250}.${(bucket >> 8) & 255}.${bucket & 255}`,
      'X-Forwarded-Proto': 'https',
      'Content-Type': 'application/json',
    },
    extra,
  );
  if (token) {
    result.Authorization = `Bearer ${token}`;
  }
  return result;
}

export function record(response) {
  if (response.status >= 500) {
    serverErrors.add(1);
  }
  if (response.status === 429) {
    rateLimited.add(1);
  }
  return response;
}

export function ok(response, name, status = 200) {
  record(response);
  return check(response, { [name]: (r) => r.status === status });
}

const tokens = {};

function login(script, email, password) {
  const cached = tokens[email];
  if (cached && Date.now() - cached.at < TOKEN_LIFETIME_MS) {
    return cached.token;
  }
  const response = http.post(`${BASE_URL}/api/Auth/login`, JSON.stringify({ email, password }), {
    headers: headers(script),
    tags: { kind: 'login', name: 'login' },
  });
  if (!ok(response, 'login 200')) {
    sleep(1);
    return null;
  }
  tokens[email] = { token: response.json('token'), at: Date.now() };
  return tokens[email].token;
}

export const patientToken = (script) =>
  login(script, `perf-patient-${exec.vu.idInTest % PATIENTS}@patientbooking.test`, __ENV.PATIENT_PASSWORD);

export const employeeToken = (script) =>
  login(script, `perf-employee-${exec.vu.idInTest % EMPLOYEES}@patientbooking.test`, __ENV.EMPLOYEE_PASSWORD);

// Each VU owns one day per script and walks its 64 quarter-hour slots, so two VUs never overlap or
// contend for a booking number. New clinics open 06:00 to 22:00 UTC and close on Sundays.
export function slot(script, n) {
  let remaining = script * 300 + (exec.vu.idInTest % 250);
  const day = new Date();
  day.setUTCHours(0, 0, 0, 0);
  day.setUTCDate(day.getUTCDate() + 3);
  while (day.getUTCDay() === 0 || remaining > 0) {
    if (day.getUTCDay() !== 0) {
      remaining--;
    }
    day.setUTCDate(day.getUTCDate() + 1);
  }
  day.setUTCMinutes(6 * 60 + (n % 64) * 15);
  return day.toISOString();
}

export const bookingBody = (start) =>
  JSON.stringify({ clinicId: CLINIC_ID, appointmentStartUtc: start, durationMinutes: 15 });

export const trendStats = ['avg', 'min', 'med', 'max', 'p(95)', 'p(99)'];

export function summary(name, data) {
  const lines = [];
  for (const [metric, value] of Object.entries(data.metrics)) {
    for (const [expression, result] of Object.entries(value.thresholds || {})) {
      lines.push(`${result.ok ? 'PASS' : 'FAIL'} ${metric} ${expression}`);
    }
  }
  return { [`/results/k6-${name}.json`]: JSON.stringify(data), stdout: `${lines.join('\n')}\n` };
}
