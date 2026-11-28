import { Trend, Counter } from 'k6/metrics';

export const BASE_URL = (__ENV.BASE_URL || 'http://localhost:5250').replace(/\/+$/, '');
export const API_KEY = __ENV.API_KEY || '';

export const edgeTotalLatencyMs = new Trend('gatesight_edge_total_latency_ms', true);
export const edgePreprocessMs = new Trend('gatesight_edge_preprocess_ms', true);
export const edgeSqliteCommitMs = new Trend('gatesight_edge_sqlite_commit_ms', true);
export const edgeAllowedTotal = new Counter('gatesight_edge_allowed_total');
export const edgeDeniedTotal = new Counter('gatesight_edge_denied_total');
export const edgeDebouncedTotal = new Counter('gatesight_edge_debounced_total');

export function jsonHeaders(includeApiKey = false) {
  const headers = { 'Content-Type': 'application/json' };
  if (includeApiKey && API_KEY) {
    headers['X-Api-Key'] = API_KEY;
  }
  return headers;
}

const LETTERS = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ';

export function buildUniqueMercosulPlate(vu, iter) {
  const n = ((vu * 997) + iter) % 260000;
  const l0 = LETTERS[Math.floor(n / 10000) % 26];
  const l1 = LETTERS[Math.floor(n / 1000) % 26];
  const l2 = LETTERS[(vu + iter) % 26];
  const d3 = String(Math.floor(n / 100) % 10);
  const l4 = LETTERS[Math.floor(n / 10) % 26];
  const d5 = String(Math.floor(n / 10) % 10);
  const d6 = String(n % 10);
  return `${l0}${l1}${l2}${d3}${l4}${d5}${d6}`;
}

export function recordSimulationTelemetry(payload) {
  if (!payload) return;

  if (payload.stageTimingsMs) {
    edgeTotalLatencyMs.add(payload.stageTimingsMs.total ?? 0);
    edgePreprocessMs.add(payload.stageTimingsMs.preprocess ?? 0);
    edgeSqliteCommitMs.add(payload.stageTimingsMs.sqliteCommit ?? 0);
  }

  if (payload.decision === 'Allow') {
    edgeAllowedTotal.add(1);
  } else if (payload.decision === 'DebounceIgnored') {
    edgeDebouncedTotal.add(1);
  } else if (payload.decision === 'DenyBlacklisted' || payload.decision === 'DenyUnknown') {
    edgeDeniedTotal.add(1);
  }
}
