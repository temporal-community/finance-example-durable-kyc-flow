// Compliance Console — wires the three views to the API endpoints.
//   GET /customers                                      → queue + audit lists
//   GET /customers/{customerId}                          → case detail (live state)
//   POST /customers/{customerId}/review                  → submit Approve / Decline

const REVIEWER_ID = 'officer-007';
const AUTO_REFRESH_INTERVAL_MS = 5000;

let autoRefreshTimer = null;
let lastQueueCount = 0;

// --- Fetch helpers ---

async function fetchCustomers(status) {
  const url = status
    ? `/customers?status=${encodeURIComponent(status)}`
    : '/customers';
  const r = await fetch(url);
  if (!r.ok) throw new Error(`GET ${url} → ${r.status}`);
  return r.json();
}

async function fetchCase(customerId) {
  const r = await fetch(`/customers/${customerId}`);
  if (r.status === 404) return null;
  if (!r.ok) throw new Error(`GET /customers/${customerId} → ${r.status}`);
  return r.json();
}

async function submitDecision(customerId, kind, notes) {
  const r = await fetch(`/customers/${customerId}/review`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ kind, reviewerId: REVIEWER_ID, notes: notes || null }),
  });
  if (!r.ok) {
    const text = await r.text().catch(() => '');
    throw new Error(`POST /customers/${customerId}/review → ${r.status} ${text}`);
  }
}

// --- Helpers ---

function relativeTime(iso) {
  if (!iso) return '';
  const then = new Date(iso);
  const now = new Date();
  const diffMs = now - then;
  const diffSec = Math.max(0, Math.floor(diffMs / 1000));
  const diffMin = Math.floor(diffSec / 60);
  const diffHour = Math.floor(diffMin / 60);
  const diffDay = Math.floor(diffHour / 24);

  if (diffSec < 60) return `${diffSec}s ago`;
  if (diffMin < 60) return `${diffMin}m ago`;
  if (diffHour < 24) return `${diffHour}h ${diffMin % 60}m ago`;
  return `${diffDay}d ${diffHour % 24}h ago`;
}

function badgeClass(status) {
  switch (status) {
    case 'WaitingForReview':
    case 'CompletedActive':
    case 'CompletedDeclined':
    case 'CompletedRejected':
      return ({
        WaitingForReview: 'badge-waiting',
        CompletedActive: 'badge-active',
        CompletedDeclined: 'badge-declined',
        CompletedRejected: 'badge-rejected',
      })[status];
    case 'Active': return 'badge-active';
    case 'Declined': return 'badge-declined';
    case 'Rejected': return 'badge-rejected';
    default: return '';
  }
}

function escapeHtml(s) {
  return String(s ?? '').replace(/[&<>"']/g, c => ({
    '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;',
  })[c]);
}

function showError(message) {
  // Lightweight error UX: just alert. A toast would be nicer; not in scope here.
  alert(message);
}

// --- Views ---

async function renderQueue() {
  const list = document.getElementById('queue-list');
  const template = document.getElementById('queue-row-template');

  let waiting;
  try {
    waiting = await fetchCustomers('WaitingForReview');
  } catch (err) {
    list.innerHTML = `<p class="empty">Couldn't load queue: ${escapeHtml(err.message)}</p>`;
    return;
  }

  // Oldest waits first, so the queue surfaces the cases that need attention.
  waiting.sort((a, b) => {
    const aw = a.waitingSince || a.startedAt;
    const bw = b.waitingSince || b.startedAt;
    return new Date(aw) - new Date(bw);
  });

  list.innerHTML = '';

  if (waiting.length === 0) {
    list.innerHTML = '<p class="empty">No cases currently awaiting review.</p>';
  } else {
    waiting.forEach(c => {
      const row = template.content.cloneNode(true);
      row.querySelector('[data-field="fullName"]').textContent = c.fullName;
      row.querySelector('[data-field="customerId"]').textContent = c.customerId.slice(0, 8) + '…';

      const since = c.waitingSince || c.startedAt;
      row.querySelector('[data-field="timeWaiting"]').textContent =
        'Waiting ' + relativeTime(since).replace(' ago', '');

      const escBadge = row.querySelector('[data-field="escalationBadge"]');
      if (c.escalationCount > 0) {
        row.querySelector('.queue-row').classList.add('queue-row-escalated');
        escBadge.textContent = `⚠ ${c.escalationCount} escalation${c.escalationCount > 1 ? 's' : ''}`;
        escBadge.classList.add('badge-escalations-active');
      } else {
        escBadge.textContent = 'No escalations';
        escBadge.classList.add('badge-escalations-none');
      }

      row.querySelector('[data-field="caseLink"]').href = `#case/${c.customerId}`;
      list.appendChild(row);
    });
  }

  lastQueueCount = waiting.length;
  document.getElementById('queue-count').textContent = waiting.length;
}

async function renderCase(customerId) {
  const content = document.getElementById('case-content');
  content.innerHTML = '<p class="empty">Loading…</p>';

  let state;
  try {
    state = await fetchCase(customerId);
  } catch (err) {
    content.innerHTML = `<p class="empty">Couldn't load case: ${escapeHtml(err.message)}</p>`;
    return;
  }

  if (state === null) {
    content.innerHTML = '<p class="empty">Case not found.</p>';
    return;
  }

  // The GET /customers/{id} endpoint returns an OnboardingState (live or synthesised terminal).
  // We also need the customer's display name + DOB + IDV ref. The list endpoint has those,
  // so fetch the matching summary as well. (Could be merged into a single endpoint later.)
  let summary = null;
  try {
    const all = await fetchCustomers();
    summary = all.find(c => c.customerId === customerId) || null;
  } catch { /* show partial state if list fetch fails */ }

  const isWaiting = state.step === 'WaitingForReview';

  content.innerHTML = `
    <article class="case-card">
      <header class="case-header">
        <div>
          <h1>${escapeHtml(summary?.fullName ?? 'Customer')}</h1>
          <p class="meta">Customer ID <code>${escapeHtml(customerId)}</code></p>
        </div>
        <span class="badge ${badgeClass(state.step)}">${escapeHtml(state.step)}</span>
      </header>

      ${(state.escalationCount ?? 0) > 0 ? `
      <div class="escalation-banner" role="alert">
        <span class="escalation-banner-icon" aria-hidden="true">⚠</span>
        <div>
          <strong>Escalated ${state.escalationCount} time${state.escalationCount > 1 ? 's' : ''}</strong>
          <span class="escalation-banner-note">This case has breached the review SLA and needs attention.</span>
        </div>
      </div>` : ''}

      <section class="case-info">
        <dl>
          ${summary?.fullName ? `
          <div>
            <dt>Full name</dt>
            <dd>${escapeHtml(summary.fullName)}</dd>
          </div>` : ''}
          <div>
            <dt>Started</dt>
            <dd title="${escapeHtml(state.startedAt)}">${relativeTime(state.startedAt)}</dd>
          </div>
          ${state.waitingSince ? `
          <div>
            <dt>Waiting since</dt>
            <dd title="${escapeHtml(state.waitingSince)}">${relativeTime(state.waitingSince)}</dd>
          </div>` : ''}
          <div>
            <dt>Escalations</dt>
            <dd>${state.escalationCount ?? 0}</dd>
          </div>
          ${summary?.activatedAt ? `
          <div>
            <dt>Activated</dt>
            <dd title="${escapeHtml(summary.activatedAt)}">${relativeTime(summary.activatedAt)}</dd>
          </div>` : ''}
          ${summary?.declinedAt ? `
          <div>
            <dt>Declined</dt>
            <dd title="${escapeHtml(summary.declinedAt)}">${relativeTime(summary.declinedAt)}</dd>
          </div>` : ''}
          ${summary?.rejectedAt ? `
          <div>
            <dt>Rejected</dt>
            <dd title="${escapeHtml(summary.rejectedAt)}">${relativeTime(summary.rejectedAt)}</dd>
          </div>` : ''}
        </dl>
      </section>

      ${isWaiting ? `
      <section class="case-decision">
        <h2>Submit decision</h2>
        <form id="decision-form" onsubmit="return false;">
          <label>Notes (optional)
            <textarea name="notes" rows="3" placeholder="e.g. address verified against utility bill"></textarea>
          </label>
          <div class="actions">
            <button type="button" class="btn btn-approve" data-decision="Approve">Approve</button>
            <button type="button" class="btn btn-decline" data-decision="Decline">Decline</button>
          </div>
          <p class="reviewer-info">Submitting as <strong>${escapeHtml(REVIEWER_ID)}</strong></p>
        </form>
      </section>` : ''}
    </article>
  `;

  if (isWaiting) {
    content.querySelectorAll('button[data-decision]').forEach(btn => {
      btn.addEventListener('click', () => handleDecision(customerId, btn.dataset.decision));
    });
  }
}

async function handleDecision(customerId, decision) {
  const notes = document.querySelector('#decision-form textarea[name="notes"]')?.value || '';

  // Disable buttons to prevent double-submit
  document.querySelectorAll('#decision-form button').forEach(b => b.disabled = true);

  try {
    await submitDecision(customerId, decision, notes);
    // After submitting, jump back to the queue so the officer sees the case has left.
    location.hash = '#queue';
  } catch (err) {
    showError(`Couldn't submit decision: ${err.message}`);
    document.querySelectorAll('#decision-form button').forEach(b => b.disabled = false);
  }
}

async function renderAudit() {
  const filter = document.getElementById('audit-filter').value;
  const tbody = document.getElementById('audit-body');
  tbody.innerHTML = '<tr><td colspan="4" class="empty">Loading…</td></tr>';

  let all;
  try {
    all = await fetchCustomers();
  } catch (err) {
    tbody.innerHTML = `<tr><td colspan="4" class="empty">Couldn't load: ${escapeHtml(err.message)}</td></tr>`;
    return;
  }

  // Terminal-only, optionally filtered.
  const terminal = all.filter(c =>
    ['Active', 'Declined', 'Rejected'].includes(c.status) &&
    (!filter || c.status === filter)
  );

  terminal.sort((a, b) => {
    const aDecided = a.activatedAt || a.declinedAt || a.rejectedAt;
    const bDecided = b.activatedAt || b.declinedAt || b.rejectedAt;
    return new Date(bDecided) - new Date(aDecided);
  });

  tbody.innerHTML = '';

  if (terminal.length === 0) {
    tbody.innerHTML = '<tr><td colspan="4" class="empty">No cases match the filter.</td></tr>';
    return;
  }

  terminal.forEach(c => {
    const decidedAt = c.activatedAt || c.declinedAt || c.rejectedAt;
    const row = document.createElement('tr');
    row.innerHTML = `
      <td><a href="#case/${escapeHtml(c.customerId)}">${escapeHtml(c.fullName)}</a></td>
      <td><span class="badge ${badgeClass(c.status)}">${escapeHtml(c.status)}</span></td>
      <td title="${escapeHtml(c.startedAt)}">${relativeTime(c.startedAt)}</td>
      <td title="${escapeHtml(decidedAt || '')}">${decidedAt ? relativeTime(decidedAt) : ''}</td>
    `;
    tbody.appendChild(row);
  });
}

// --- Auto-refresh ---

function startAutoRefresh() {
  stopAutoRefresh();
  autoRefreshTimer = setInterval(() => {
    if (location.hash === '#queue' || location.hash === '' || location.hash === '#') {
      renderQueue();
    }
  }, AUTO_REFRESH_INTERVAL_MS);
}

function stopAutoRefresh() {
  if (autoRefreshTimer) {
    clearInterval(autoRefreshTimer);
    autoRefreshTimer = null;
  }
}

// --- Routing ---

function renderRoute() {
  const hash = location.hash || '#queue';
  const [view, ...args] = hash.slice(1).split('/');

  document.querySelectorAll('section[data-view]').forEach(s => s.hidden = true);
  const target = document.querySelector(`section[data-view="${view}"]`);
  if (!target) {
    location.hash = '#queue';
    return;
  }
  target.hidden = false;

  document.querySelectorAll('nav.tabs a').forEach(a => {
    a.classList.toggle('active', a.dataset.tab === view);
  });

  if (view === 'queue') renderQueue();
  else if (view === 'case') renderCase(args[0]);
  else if (view === 'audit') renderAudit();
}

// --- Wire-up ---

document.addEventListener('DOMContentLoaded', () => {
  window.addEventListener('hashchange', renderRoute);

  document.getElementById('audit-filter').addEventListener('change', renderAudit);

  renderRoute();
  startAutoRefresh();
});
