import http from 'k6/http';
import { check, sleep } from 'k6';
import {
  BASE_URL,
  jsonHeaders,
  buildUniqueMercosulPlate,
  recordSimulationTelemetry,
} from './lib/config.js';

export const options = {
  vus: 6,
  duration: '20s',
  thresholds: {
    http_req_failed: ['rate==0'],
    gatesight_edge_total_latency_ms: ['p(95)<50'],
  },
};

export function setup() {
  const res = http.post(
    `${BASE_URL}/api/sync/network-mode`,
    JSON.stringify({ offline: true }),
    { headers: jsonHeaders(true) }
  );
  check(res, { 'switched edge node to offline WAL mode': (r) => r.status === 200 });
}

export default function () {
  const plate = buildUniqueMercosulPlate(__VU, __ITER);
  const res = http.post(
    `${BASE_URL}/api/gate/simulate/vehicle`,
    JSON.stringify({
      gateId: `GATE-OFF-${__VU % 3}`,
      plate,
      frameCount: 3,
      includeImageDataUrl: false,
    }),
    { headers: jsonHeaders() }
  );

  check(res, {
    'offline simulation HTTP 200': (r) => r.status === 200,
    'queued offline in SQLite WAL': (r) => r.json('offlineQueued') === true,
  });

  if (res.status === 200) {
    recordSimulationTelemetry(res.json());
  }

  sleep(0.2);
}

export function teardown() {
  const reconnect = http.post(
    `${BASE_URL}/api/sync/network-mode`,
    JSON.stringify({ offline: false }),
    { headers: jsonHeaders(true) }
  );
  check(reconnect, { 'reconnected edge node': (r) => r.status === 200 });

  for (let i = 0; i < 30; i++) {
    const outbox = http.get(`${BASE_URL}/api/sync/outbox`);
    if (outbox.status === 200 && outbox.json('pending') === 0) {
      check(outbox, {
        'outbox fully drained after reconnect': (r) => r.json('pending') === 0 && r.json('deadLetter') === 0,
      });
      return;
    }
    sleep(0.25);
  }
}
