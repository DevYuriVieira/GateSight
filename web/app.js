import { GateCanvasRenderer } from '/gate-canvas.js';

const canvas = new GateCanvasRenderer(document.getElementById('gateCanvas'));
const el = (id) => document.getElementById(id);

let isOffline = false;
let sseAbortController = null;
let sseReconnectTimer = null;
const recentPassages = [];

function escapeHtml(value) {
  return String(value ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

const apiKeyInput = el('apiKeyInput');
if (apiKeyInput) {
  apiKeyInput.value = sessionStorage.getItem('gatesight_api_key') || '';
  apiKeyInput.addEventListener('input', () => {
    sessionStorage.setItem('gatesight_api_key', apiKeyInput.value.trim());
  });
  apiKeyInput.addEventListener('change', () => {
    loadInitialState();
    loadPolicies();
    connectSse();
  });
}

function buildHeaders(includeJson = false) {
  const headers = {};
  if (includeJson) {
    headers['Content-Type'] = 'application/json';
  }
  const key = apiKeyInput?.value.trim();
  if (key) {
    headers['X-Api-Key'] = key;
  }
  return headers;
}

async function reportIfFailed(res, errorElementId = 'actionError') {
  const errEl = el(errorElementId);
  if (res.ok) {
    if (errEl) errEl.hidden = true;
    return true;
  }
  const problem = await res.json().catch(() => null);
  if (errEl) {
    errEl.textContent = problem?.detail || `Request failed (HTTP ${res.status})`;
    errEl.hidden = false;
  }
  return false;
}

async function loadInitialState() {
  const res = await fetch('/api/gate/state', { headers: buildHeaders(false) });
  if (!res.ok) return;
  const state = await res.json();

  el('providerPill').textContent = `PROVIDER: ${state.provider.toUpperCase()}`;
  updateNetworkUi(state.offlineSimulated);
  updateOutboxUi(state.outbox.pending, state.outbox.sent, state.outbox.deadLetter);
  updateMetricsUi(state.metrics);

  if (state.barrier?.state) {
    updateBarrierUi(state.barrier.state);
  }

  recentPassages.length = 0;
  for (const p of state.recentPassages || []) {
    recentPassages.push({
      timeUtc: p.capturedAtUtc,
      plate: p.plate,
      decision: p.decision,
      confidence: p.confidence,
      offlineMode: p.offlineMode,
      latencyMs: p.stageTimings?.totalMs ?? 0
    });
  }
  renderPassagesTable();
}

const sseEventHandlers = {
  'frame.processed': (d) => {
    el('rawOcrValue').textContent = d.rawOcr || '—';
    el('normPlateValue').textContent = d.normalizedPlate || 'INVALID';
    el('formatValue').textContent = `${d.plateFormat} (${d.correctionCount} corr.)`;
    el('confidenceValue').textContent = `${(d.confidence * 100).toFixed(1)}%`;

    const label = d.normalizedPlate
      ? `${d.normalizedPlate} • ${(d.confidence * 100).toFixed(0)}%`
      : 'UNRECOGNIZED';
    canvas.setFrame(d.imageDataUrl, d.bbox, label);

    if (d.timingsMs) {
      el('lastLatencyBadge').textContent = `${d.timingsMs.total.toFixed(2)} ms`;
      el('lastLatencyBadge').className = d.timingsMs.total < 50 ? 'badge badge-ok' : 'badge badge-denied';
    }
  },
  'consensus.updated': (d) => {
    el('consensusBadge').textContent = d.isFastTrack
      ? `FAST-TRACK: ${d.winningPlate}`
      : d.status.toUpperCase();
    el('consensusBadge').className = d.status === 'Reached' ? 'badge badge-ok' : 'badge badge-neutral';

    const container = el('consensusBars');
    if (!d.candidates || d.candidates.length === 0) {
      container.innerHTML = '<p class="empty-hint">Window cleared — waiting for next vehicle.</p>';
      return;
    }

    container.innerHTML = d.candidates
      .map((c) => {
        const pct = Math.min(100, (c.weightedScore / 2.4) * 100);
        return `
          <div class="cand-row">
            <strong>${escapeHtml(c.plate)}</strong>
            <div class="cand-track"><div class="cand-fill" style="width:${pct.toFixed(1)}%"></div></div>
            <span>${Number(c.votes) || 0} votes • ${Number(c.weightedScore || 0).toFixed(2)}</span>
          </div>`;
      })
      .join('');
  },
  'gate.decision': (d) => {
    updateBarrierUi(d.barrierState);

    recentPassages.unshift({
      timeUtc: d.decidedAtUtc,
      plate: d.plate,
      decision: d.decision,
      confidence: d.confidence,
      offlineMode: d.offlineMode,
      latencyMs: d.totalLatencyMs
    });
    if (recentPassages.length > 20) recentPassages.pop();
    renderPassagesTable();
  },
  'sync.state': (d) => {
    updateNetworkUi(d.offlineSimulated);
    updateOutboxUi(d.pendingCount, d.sentCount, d.deadLetterCount);
  },
  'metrics.tick': (d) => {
    updateMetricsUi(d);
  }
};

function dispatchSseFrame(rawFrame) {
  const normalized = rawFrame.replaceAll('\r\n', '\n');
  if (!normalized || normalized.startsWith(':')) {
    return;
  }

  let eventName = 'message';
  const dataLines = [];
  for (const line of normalized.split('\n')) {
    if (line.startsWith('event:')) {
      eventName = line.slice(6).trim();
    } else if (line.startsWith('data:')) {
      dataLines.push(line.slice(5).trimStart());
    }
  }

  if (dataLines.length === 0) {
    return;
  }

  const handler = sseEventHandlers[eventName];
  if (handler) {
    handler(JSON.parse(dataLines.join('\n')));
  }
}

async function connectSse() {
  if (sseReconnectTimer) {
    clearTimeout(sseReconnectTimer);
    sseReconnectTimer = null;
  }

  if (sseAbortController) {
    sseAbortController.abort();
  }

  const controller = new AbortController();
  sseAbortController = controller;

  try {
    const res = await fetch('/api/gate/stream', {
      headers: buildHeaders(false),
      signal: controller.signal
    });

    if (!res.ok || !res.body) {
      el('ssePill').textContent = res.status === 401 ? 'SSE: UNAUTHORIZED' : 'SSE: RECONNECTING';
      el('ssePill').className = res.status === 401 ? 'pill pill-danger' : 'pill pill-warn';
      if (res.status !== 401 && !controller.signal.aborted) {
        sseReconnectTimer = setTimeout(connectSse, 2000);
      }
      return;
    }

    el('ssePill').textContent = 'SSE: CONNECTED';
    el('ssePill').className = 'pill pill-ok';

    const reader = res.body.getReader();
    const decoder = new TextDecoder();
    let buffer = '';

    while (true) {
      const { value, done } = await reader.read();
      if (done) break;

      buffer += decoder.decode(value, { stream: true });
      let separatorIdx;
      while ((separatorIdx = buffer.search(/\r?\n\r?\n/)) !== -1) {
        const match = buffer.match(/\r?\n\r?\n/);
        const sepLen = match ? match[0].length : 2;
        const frame = buffer.slice(0, separatorIdx);
        buffer = buffer.slice(separatorIdx + sepLen);
        dispatchSseFrame(frame);
      }
    }
  } catch (err) {
    if (controller.signal.aborted) {
      return;
    }
  }

  if (!controller.signal.aborted) {
    el('ssePill').textContent = 'SSE: RECONNECTING';
    el('ssePill').className = 'pill pill-warn';
    sseReconnectTimer = setTimeout(connectSse, 2000);
  }
}

function updateBarrierUi(state) {
  canvas.setBarrierState(state);
  const badge = el('barrierBadge');
  badge.textContent = `BARRIER ${state.toUpperCase()}`;
  badge.className = state === 'Open'
    ? 'badge badge-open'
    : state === 'Denied'
      ? 'badge badge-denied'
      : 'badge badge-closed';
}

function updateNetworkUi(offline) {
  isOffline = Boolean(offline);
  const pill = el('networkPill');
  const btn = el('networkToggleBtn');

  if (isOffline) {
    pill.textContent = 'NETWORK: OFFLINE (WAL)';
    pill.className = 'pill pill-danger';
    btn.textContent = 'Reconnect & Drain Outbox';
    btn.className = 'btn btn-online';
  } else {
    pill.textContent = 'NETWORK: ONLINE';
    pill.className = 'pill pill-ok';
    btn.textContent = 'Cut Network (Offline WAL)';
    btn.className = 'btn btn-offline';
  }
}

function updateOutboxUi(pending, sent, dlq) {
  el('outboxPending').textContent = pending ?? 0;
  el('outboxSent').textContent = sent ?? 0;
  el('outboxDlq').textContent = dlq ?? 0;
}

function updateMetricsUi(m) {
  if (!m) return;
  el('p50Val').textContent = `${(m.p50Ms ?? 0).toFixed(2)} ms`;
  el('p95Val').textContent = `${(m.p95Ms ?? 0).toFixed(2)} ms`;
  el('p99Val').textContent = `${(m.p99Ms ?? 0).toFixed(2)} ms`;
  el('correctionsVal').textContent = m.totalCorrections ?? 0;

  const avg = m.stageAveragesMs || {};
  const pre = avg.preprocess ?? 0;
  const det = avg.detect ?? 0;
  const ocr = avg.ocr ?? 0;
  const dec = avg.consensusAndDecision ?? 0;
  const sql = avg.sqliteCommit ?? 0;

  el('avgPre').textContent = pre.toFixed(2);
  el('avgDet').textContent = det.toFixed(2);
  el('avgOcr').textContent = ocr.toFixed(2);
  el('avgDec').textContent = dec.toFixed(2);
  el('avgSql').textContent = sql.toFixed(2);

  const scale = (ms) => `${Math.min(100, (ms / 50) * 100).toFixed(2)}%`;
  el('segPre').style.width = scale(pre);
  el('segDet').style.width = scale(det);
  el('segOcr').style.width = scale(ocr);
  el('segDec').style.width = scale(dec);
  el('segSql').style.width = scale(sql);
}

function renderPassagesTable() {
  const tbody = el('passagesBody');
  if (recentPassages.length === 0) {
    tbody.innerHTML = '<tr><td colspan="6" class="empty-hint">No passages recorded yet.</td></tr>';
    return;
  }

  tbody.innerHTML = recentPassages
    .map((p) => {
      const ts = p.timeUtc ? new Date(p.timeUtc).toISOString().slice(11, 19) : '—';
      const cls = p.decision === 'Allow'
        ? 'tag-allow'
        : p.decision === 'DebounceIgnored'
          ? 'tag-debounce'
          : 'tag-deny';
      return `
        <tr>
          <td>${escapeHtml(ts)}</td>
          <td><strong>${escapeHtml(p.plate)}</strong></td>
          <td class="${cls}">${escapeHtml(p.decision)}</td>
          <td>${((p.confidence ?? 0) * 100).toFixed(1)}%</td>
          <td>${p.offlineMode ? 'OFFLINE WAL' : 'ONLINE'}</td>
          <td>${(p.latencyMs ?? 0).toFixed(2)} ms</td>
        </tr>`;
    })
    .join('');
}

async function simulateVehicle(payload) {
  const res = await fetch('/api/gate/simulate/vehicle', {
    method: 'POST',
    headers: buildHeaders(true),
    body: JSON.stringify(payload)
  });
  await reportIfFailed(res);
}

document.querySelectorAll('[data-action]').forEach((button) => {
  button.addEventListener('click', async () => {
    const action = button.dataset.action;
    button.disabled = true;
    try {
      if (action === 'authorized') {
        await simulateVehicle({ gateId: 'GATE-N1', plate: 'ABC1D23', frameCount: 3 });
      } else if (action === 'blacklisted') {
        await simulateVehicle({ gateId: 'GATE-N1', plate: 'BAD0X99', frameCount: 3 });
      } else if (action === 'blurry') {
        await simulateVehicle({
          gateId: 'GATE-N1',
          plate: 'ABC1D23',
          frameCount: 4,
          injectBlurryFrames: 1,
          injectOcrConfusion: true
        });
      } else if (action === 'antipassback') {
        await simulateVehicle({ gateId: 'GATE-N1', plate: 'VIP9Z99', frameCount: 3 });
        await simulateVehicle({ gateId: 'GATE-N1', plate: 'VIP9Z99', frameCount: 3 });
      } else if (action === 'burst') {
        const res = await fetch('/api/gate/simulate/burst', {
          method: 'POST',
          headers: buildHeaders(true),
          body: JSON.stringify({ gateId: 'GATE-N1', vehicleCount: 10, includeImageDataUrl: true })
        });
        await reportIfFailed(res);
      } else if (action === 'async-channel') {
        for (let i = 0; i < 3; i++) {
          const res = await fetch('/api/gate/frames/async', {
            method: 'POST',
            headers: buildHeaders(true),
            body: JSON.stringify({ gateId: 'GATE-N1', plateHint: 'ABC1D23', includeImageDataUrl: true })
          });
          if (!(await reportIfFailed(res))) break;
        }
      } else if (action === 'toggle-network') {
        const res = await fetch('/api/sync/network-mode', {
          method: 'POST',
          headers: buildHeaders(true),
          body: JSON.stringify({ offline: !isOffline })
        });
        await reportIfFailed(res);
      }
    } finally {
      button.disabled = false;
    }
  });
});

el('customSimBtn').addEventListener('click', async () => {
  const plate = el('customPlateInput').value.trim().toUpperCase();
  if (!plate) return;
  await simulateVehicle({ gateId: 'GATE-N1', plate, frameCount: 3 });
});

async function loadPolicies() {
  const res = await fetch('/api/policies', { headers: buildHeaders(false) });
  if (!res.ok) return;
  const data = await res.json();
  el('policySnapshotBadge').textContent = `Snapshot v${data.snapshotVersion} (${data.count})`;

  const tbody = el('policiesBody');
  const items = data.items || [];
  if (items.length === 0) {
    tbody.innerHTML = '<tr><td colspan="6" class="empty-hint">No policies loaded in L1 cache.</td></tr>';
    return;
  }

  tbody.innerHTML = items
    .map((p) => {
      const cls = p.accessRule === 'Blacklisted' ? 'tag-deny' : 'tag-allow';
      const safePlate = escapeHtml(p.plate);
      const safeOwner = p.ownerLabel ? escapeHtml(p.ownerLabel) : '—';
      return `
        <tr>
          <td><strong>${safePlate}</strong></td>
          <td class="${cls}">${escapeHtml(p.accessRule)}</td>
          <td>${escapeHtml(p.vehicleType)}</td>
          <td>${safeOwner}</td>
          <td>v${Number(p.version) || 1}</td>
          <td><button class="btn btn-danger btn-xs" data-remove-plate="${safePlate}">Remove</button></td>
        </tr>`;
    })
    .join('');

  tbody.querySelectorAll('[data-remove-plate]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const plate = btn.dataset.removePlate;
      const delRes = await fetch(`/api/policies/${encodeURIComponent(plate)}`, {
        method: 'DELETE',
        headers: buildHeaders(false)
      });
      if (await reportIfFailed(delRes, 'policyError')) {
        await loadPolicies();
      }
    });
  });
}

el('policyForm').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  const errEl = el('policyError');
  errEl.hidden = true;

  const plate = el('policyPlateInput').value.trim().toUpperCase();
  if (!plate) return;

  const res = await fetch(`/api/policies/${encodeURIComponent(plate)}`, {
    method: 'PUT',
    headers: buildHeaders(true),
    body: JSON.stringify({
      accessRule: el('policyRuleSelect').value,
      vehicleType: el('policyVehicleSelect').value,
      ownerLabel: el('policyOwnerInput').value.trim() || null
    })
  });

  if (!res.ok) {
    const problem = await res.json().catch(() => null);
    errEl.textContent = problem?.detail || `Failed to save policy (HTTP ${res.status})`;
    errEl.hidden = false;
    return;
  }

  el('policyPlateInput').value = '';
  el('policyOwnerInput').value = '';
  await loadPolicies();
});

loadInitialState();
loadPolicies();
connectSse();
