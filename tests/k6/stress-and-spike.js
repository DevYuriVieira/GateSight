import http from 'k6/http';
import { check, sleep } from 'k6';
import {
  BASE_URL,
  jsonHeaders,
  buildUniqueMercosulPlate,
  recordSimulationTelemetry,
} from './lib/config.js';

export const options = {
  scenarios: {
    rush_hour_spike: {
      executor: 'ramping-vus',
      startVUs: 0,
      stages: [
        { duration: '10s', target: 10 },
        { duration: '15s', target: 40 },
        { duration: '20s', target: 40 },
        { duration: '10s', target: 0 },
      ],
      exec: 'vehicleTraffic',
    },
    concurrent_policy_updates: {
      executor: 'constant-vus',
      vus: 2,
      duration: '55s',
      exec: 'policySwapTraffic',
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'],
    http_req_duration: ['p(95)<250'],
    gatesight_edge_total_latency_ms: ['p(95)<50'],
  },
};

export function vehicleTraffic() {
  const plate = buildUniqueMercosulPlate(__VU, __ITER);
  const res = http.post(
    `${BASE_URL}/api/gate/simulate/vehicle`,
    JSON.stringify({
      gateId: `GATE-SPK-${__VU % 6}`,
      plate,
      frameCount: 3,
      injectBlurryFrames: 0,
      injectOcrConfusion: false,
      includeImageDataUrl: false,
    }),
    { headers: jsonHeaders() }
  );

  check(res, {
    'spike request succeeded': (r) => r.status === 200,
    'no SQLITE_BUSY / 5xx': (r) => r.status < 500,
  });

  if (res.status === 200) {
    recordSimulationTelemetry(res.json());
  }

  sleep(0.05);
}

export function policySwapTraffic() {
  const plate = `K6S${__VU % 10}A${String(__ITER % 100).padStart(2, '0')}`;
  const put = http.put(
    `${BASE_URL}/api/policies/${plate}`,
    JSON.stringify({
      accessRule: __ITER % 2 === 0 ? 'Authorized' : 'Vip',
      vehicleType: 'EV',
      ownerLabel: `k6-swap-${__ITER}`,
    }),
    { headers: jsonHeaders(true) }
  );

  check(put, { 'atomic L1 policy upsert succeeded': (r) => r.status === 200 });
  sleep(0.25);
}
