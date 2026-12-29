// Hub fan-out over WebSockets. Every third VU is staff and only listens; patients listen and write.
// JSON protocol on purpose: MessagePack needs a decoder far larger than a small helper in plain JavaScript,
// and PatientBooking.Benchmarks already compares the two formats.
import http from 'k6/http';
import exec from 'k6/execution';
import { check } from 'k6';
import { Counter, Trend } from 'k6/metrics';
import { WebSocket } from 'k6/websockets';
import {
  BASE_URL, DURATIONS, bookingBody, employeeToken, headers, markPhase, patientToken, record, scenarios, slot,
  summary, thresholds, trendStats, vus,
} from './lib.js';

export { quiet } from './lib.js';

const SCRIPT = 3;
const SEPARATOR = '\x1e';
const load = vus(30, 60);
const events = new Counter('hub_events');
// From sending the create request to receiving the caller's own BookingStateChanged.
const pushLatency = new Trend('hub_push_latency', true);

export const options = {
  scenarios: scenarios((phase) => ({
    executor: 'per-vu-iterations',
    vus: load[phase],
    iterations: 1,
    maxDuration: `${DURATIONS[phase]}s`,
    exec: 'listen',
  })),
  summaryTrendStats: trendStats,
  thresholds: thresholds({
    hub_events: ['count>0'],
    hub_push_latency: ['max>=0'],
    'http_req_duration{kind:write}': ['max>=0'],
  }),
};

let n = 0;

export function listen() {
  markPhase();
  const staff = exec.vu.idInTest % 3 === 0;
  const token = staff ? employeeToken(SCRIPT) : patientToken(SCRIPT);
  if (!token) {
    return;
  }

  const url = `${BASE_URL.replace(/^http/, 'ws')}/hubs/clinic-ops?access_token=${token}`;
  const socket = new WebSocket(url, null, { headers: headers(SCRIPT), tags: { name: 'hub' } });
  // Stop writing early enough for the last cancel to finish before maxDuration.
  const lifetime = Math.max(DURATIONS[__ENV.PHASE] - 3, 2) * 1000;
  const openedAt = Date.now();
  let connected = false;
  let closing = false;
  let pinger;
  // Both keyed by booking id, because the push can arrive before the create response.
  const sentAtById = new Map();
  const pushedById = new Map();

  const send = (message) => socket.send(JSON.stringify(message) + SEPARATOR);

  const measure = (id) => {
    if (sentAtById.has(id) && pushedById.has(id)) {
      pushLatency.add(pushedById.get(id).at - sentAtById.get(id));
    }
  };

  async function write() {
    if (closing) {
      return;
    }
    const start = slot(SCRIPT, n++);
    const key = { 'Idempotency-Key': `fanout-${exec.vu.idInTest}-${n}-${Date.now()}` };
    const sentAt = Date.now();
    const created = record(
      await http.asyncRequest('POST', `${BASE_URL}/api/Booking`, bookingBody(start), {
        headers: headers(SCRIPT, token, key),
        tags: { kind: 'write', name: 'create' },
      }),
    );
    if (check(created, { 'create 200': (r) => r.status === 200 })) {
      const id = created.json('id');
      sentAtById.set(id, sentAt);
      measure(id);
      const cancelled = record(
        await http.asyncRequest('DELETE', `${BASE_URL}/api/Booking/${id}`, null, {
          headers: headers(SCRIPT, token),
          tags: { kind: 'write', name: 'cancel' },
        }),
      );
      check(cancelled, { 'cancel 204': (r) => r.status === 204 });
    }
    if (!closing) {
      setTimeout(write, 2000);
    } else {
      socket.close();
    }
  }

  let writing = false;

  socket.onopen = () => {
    send({ protocol: 'json', version: 1 });
  };

  socket.onmessage = (message) => {
    for (const frame of message.data.split(SEPARATOR)) {
      if (!frame) {
        continue;
      }
      const data = JSON.parse(frame);
      if (!connected) {
        connected = true;
        check(data, { 'hub handshake': (d) => !d.error });
        pinger = setInterval(() => send({ type: 6 }), 10000);
        if (!staff) {
          writing = true;
          setTimeout(write, Math.random() * 1000);
        }
      } else if (data.type === 1) {
        events.add(1, { target: data.target });
        if (!staff && data.target === 'BookingStateChanged' && data.arguments[0].status === 'Scheduled') {
          const id = data.arguments[0].bookingId;
          if (pushedById.has(id)) {
            pushedById.get(id).count++;
          } else {
            pushedById.set(id, { at: Date.now(), count: 1 });
            measure(id);
          }
        }
      }
    }
  };

  socket.onerror = () => {
    check(null, { 'hub socket has no errors': () => false });
  };

  socket.onclose = () => {
    closing = true;
    clearInterval(pinger);
    check(null, {
      'hub connected': () => connected,
      'hub stayed open': () => Date.now() - openedAt >= lifetime - 100,
    });
    for (const id of sentAtById.keys()) {
      check(null, { 'every create was pushed': () => pushedById.has(id) && pushedById.get(id).count === 1 });
    }
  };

  setTimeout(() => {
    closing = true;
    // A writer closes after its request in flight, so the event for it still arrives.
    if (!writing) {
      socket.close();
    } else {
      setTimeout(() => socket.close(), 2500);
    }
  }, lifetime);
}

export const handleSummary = (data) => summary('signalr-fanout', data);
