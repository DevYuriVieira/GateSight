import http from 'k6/http';
import { check, sleep } from 'k6';
import { BASE_URL, jsonHeaders, recordSimulationTelemetry } from './lib/config.js';

export const options = {
  vus: 1,
  duration: '10s',
  thresholds: {
    http_req_failed: ['rate==0'],
    http_req_duration: ['p(95)<150'],
    gatesight_edge_total_latency_ms: ['p(95)<50'],
  },
};

export default function () {
  const live = http.get(`${BASE_URL}/health/live`);
  check(live, { 'health/live is 200': (r) => r.status === 200 });

  const ready = http.get(`${BASE_URL}/health/ready`);
  check(ready, {
    'health/ready is 200': (r) => r.status === 200,
    'sqlite journal mode is wal': (r) => r.json('sqliteJournalMode')?.toLowerCase() === 'wal',
  });

  const sim = http.post(
    `${BASE_URL}/api/gate/simulate/vehicle`,
    JSON.stringify({
      gateId: 'GATE-K6-SMOKE',
      plate: 'ABC1D23',
      frameCount: 4,
      injectBlurryFrames: 1,
      injectOcrConfusion: true,
      includeImageDataUrl: false,
    }),
    { headers: jsonHeaders() }
  );

  check(sim, {
    'simulate/vehicle is 200': (r) => r.status === 200,
    'consensus reached': (r) => r.json('consensusReached') === true,
    'decision is Allow or DebounceIgnored': (r) => ['Allow', 'DebounceIgnored'].includes(r.json('decision')),
  });

  if (sim.status === 200) {
    recordSimulationTelemetry(sim.json());
  }

  const metrics = http.get(`${BASE_URL}/metrics`);
  check(metrics, {
    'metrics is 200': (r) => r.status === 200,
    'prometheus contains gatesight series': (r) => r.body.includes('gatesight_decisions_total'),
  });

  sleep(0.5);
}
