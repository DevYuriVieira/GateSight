import http from 'k6/http';
import { check, sleep } from 'k6';
import {
  BASE_URL,
  jsonHeaders,
  buildUniqueMercosulPlate,
  recordSimulationTelemetry,
} from './lib/config.js';

export const options = {
  stages: [
    { duration: '15s', target: 5 },
    { duration: '30s', target: 15 },
    { duration: '15s', target: 0 },
  ],
  thresholds: {
    http_req_failed: ['rate<0.01'],
    http_req_duration: ['p(95)<120', 'p(99)<250'],
    gatesight_edge_total_latency_ms: ['p(95)<50'],
  },
};

export default function () {
  const gateId = `GATE-L${__VU % 4}`;
  const seeded = ['ABC1D23', 'VIP9Z99', 'MRK4E12', 'BRA2E19', 'OLD1234', 'BAD0X99'];
  const plate = __ITER % 3 === 0
    ? seeded[(__VU + __ITER) % seeded.length]
    : buildUniqueMercosulPlate(__VU, __ITER);

  const res = http.post(
    `${BASE_URL}/api/gate/simulate/vehicle`,
    JSON.stringify({
      gateId,
      plate,
      frameCount: 4,
      injectBlurryFrames: 1,
      injectOcrConfusion: true,
      includeImageDataUrl: false,
    }),
    { headers: jsonHeaders() }
  );

  check(res, {
    'vehicle simulation HTTP 200': (r) => r.status === 200,
    'consensus reached': (r) => r.json('consensusReached') === true,
    'sub-50ms edge processing': (r) => (r.json('stageTimingsMs.total') ?? 999) < 50,
  });

  if (res.status === 200) {
    recordSimulationTelemetry(res.json());
  }

  if (__ITER % 5 === 0) {
    const state = http.get(`${BASE_URL}/api/gate/state`);
    check(state, { 'gate/state is 200': (r) => r.status === 200 });
  }

  sleep(0.15);
}
