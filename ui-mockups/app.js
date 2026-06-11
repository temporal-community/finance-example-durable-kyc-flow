// Mock data for the Compliance Console concept.
// Times are anchored to a reference "now" so the relative-time labels look
// realistic when you open this in a browser. In the real implementation,
// these objects would come from GET /customers and GET /customers/{id}.

const REFERENCE_NOW = new Date();

function hoursAgo(h, m = 0) {
  const d = new Date(REFERENCE_NOW);
  d.setHours(d.getHours() - h, d.getMinutes() - m);
  return d.toISOString();
}

function daysAgo(days, h = 0) {
  const d = new Date(REFERENCE_NOW);
  d.setDate(d.getDate() - days);
  d.setHours(d.getHours() - h);
  return d.toISOString();
}

const mockCases = [
  // Waiting cases (the review queue)
  {
    customerId: '6c10aa0e-2c91-4b1c-9c1e-cb55a4ef0001',
    fullName: 'Review Required Bob',
    dateOfBirth: '1985-02-23',
    idvReference: 'IDV-002',
    status: 'WaitingForReview',
    startedAt: hoursAgo(2, 14),
    waitingSince: hoursAgo(2, 13),
    escalationCount: 0,
  },
  {
    customerId: '6c10aa0e-2c91-4b1c-9c1e-cb55a4ef0002',
    fullName: 'Reviewable Carol Anderson',
    dateOfBirth: '1992-08-08',
    idvReference: 'IDV-003',
    status: 'WaitingForReview',
    startedAt: daysAgo(3, 2),
    waitingSince: daysAgo(3, 2),
    escalationCount: 2,
  },
  {
    customerId: '6c10aa0e-2c91-4b1c-9c1e-cb55a4ef0003',
    fullName: 'Reviewable Dave Mitchell',
    dateOfBirth: '1979-06-30',
    idvReference: 'IDV-004',
    status: 'WaitingForReview',
    startedAt: hoursAgo(0, 28),
    waitingSince: hoursAgo(0, 27),
    escalationCount: 0,
  },
  {
    customerId: '6c10aa0e-2c91-4b1c-9c1e-cb55a4ef0004',
    fullName: 'Review Required Eve Patel',
    dateOfBirth: '1988-12-01',
    idvReference: 'IDV-EVE',
    status: 'WaitingForReview',
    startedAt: hoursAgo(73),
    waitingSince: hoursAgo(73),
    escalationCount: 1,
  },

  // Terminal cases (audit log)
  {
    customerId: '6c10aa0e-2c91-4b1c-9c1e-cb55a4ef0011',
    fullName: 'Alice Approver',
    dateOfBirth: '1990-04-12',
    idvReference: 'IDV-001',
    status: 'Active',
    startedAt: hoursAgo(5),
    activatedAt: hoursAgo(5, -1), // started + 1 minute
  },
  {
    customerId: '6c10aa0e-2c91-4b1c-9c1e-cb55a4ef0012',
    fullName: 'Standard Customer Frank',
    dateOfBirth: '1976-03-19',
    idvReference: 'IDV-FRANK',
    status: 'Active',
    startedAt: hoursAgo(1),
    activatedAt: hoursAgo(1, -1),
  },
  {
    customerId: '6c10aa0e-2c91-4b1c-9c1e-cb55a4ef0013',
    fullName: 'Review Required Edith',
    dateOfBirth: '1965-11-04',
    idvReference: 'IDV-EDITH',
    status: 'Declined',
    startedAt: daysAgo(1, 4),
    waitingSince: daysAgo(1, 4),
    activatedAt: null,
    declinedAt: hoursAgo(20),
    decision: {
      reviewerId: 'officer-007',
      notes: 'Address documents do not match application. Recommend reapply with verified utility bill.',
    },
  },
  {
    customerId: '6c10aa0e-2c91-4b1c-9c1e-cb55a4ef0014',
    fullName: 'Rejectable Dave',
    dateOfBirth: '1980-06-15',
    idvReference: 'IDV-005',
    status: 'Rejected',
    startedAt: hoursAgo(8),
    rejectedAt: hoursAgo(8),
  },
  {
    customerId: '6c10aa0e-2c91-4b1c-9c1e-cb55a4ef0015',
    fullName: 'Review Required Greg',
    dateOfBirth: '1983-10-25',
    idvReference: 'IDV-GREG',
    status: 'Active',
    startedAt: daysAgo(2),
    waitingSince: daysAgo(2),
    activatedAt: daysAgo(1, 12),
    decision: {
      reviewerId: 'officer-007',
      notes: 'All clear; supplementary documents on file.',
    },
  },
];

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
    case 'WaitingForReview': return 'badge-waiting';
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

// --- Views ---

function renderQueue() {
  const waiting = mockCases.filter(c => c.status === 'WaitingForReview');
  waiting.sort((a, b) => new Date(a.waitingSince) - new Date(b.waitingSince));

  const list = document.getElementById('queue-list');
  const template = document.getElementById('queue-row-template');
  list.innerHTML = '';

  if (waiting.length === 0) {
    list.innerHTML = '<p class="empty">No cases currently awaiting review.</p>';
  } else {
    waiting.forEach(c => {
      const row = template.content.cloneNode(true);
      row.querySelector('[data-field="fullName"]').textContent = c.fullName;
      row.querySelector('[data-field="customerId"]').textContent = c.customerId.slice(0, 8) + '…';
      row.querySelector('[data-field="timeWaiting"]').textContent =
        'Waiting ' + relativeTime(c.waitingSince).replace(' ago', '');

      const escBadge = row.querySelector('[data-field="escalationBadge"]');
      if (c.escalationCount > 0) {
        row.querySelector('.queue-row').classList.add('queue-row-escalated');
        escBadge.textContent = `⚠ ${c.escalationCount} escalation${c.escalationCount > 1 ? 's' : ''}`;
        escBadge.classList.add('badge-escalations-active');
      } else {
        escBadge.textContent = 'No escalations';
        escBadge.classList.add('badge-escalations-none');
      }

      const link = row.querySelector('[data-field="caseLink"]');
      link.href = `#case/${c.customerId}`;

      list.appendChild(row);
    });
  }

  document.getElementById('queue-count').textContent = waiting.length;
}

function renderCase(customerId) {
  const c = mockCases.find(c => c.customerId === customerId);
  const content = document.getElementById('case-content');

  if (!c) {
    content.innerHTML = '<p class="empty">Case not found.</p>';
    return;
  }

  const isWaiting = c.status === 'WaitingForReview';

  content.innerHTML = `
    <article class="case-card">
      <header class="case-header">
        <div>
          <h1>${escapeHtml(c.fullName)}</h1>
          <p class="meta">Customer ID <code>${escapeHtml(c.customerId)}</code></p>
        </div>
        <span class="badge ${badgeClass(c.status)}">${escapeHtml(c.status)}</span>
      </header>

      ${(c.escalationCount ?? 0) > 0 ? `
      <div class="escalation-banner" role="alert">
        <span class="escalation-banner-icon" aria-hidden="true">⚠</span>
        <div>
          <strong>Escalated ${c.escalationCount} time${c.escalationCount > 1 ? 's' : ''}</strong>
          <span class="escalation-banner-note">This case has breached the review SLA and needs attention.</span>
        </div>
      </div>` : ''}

      <section class="case-info">
        <dl>
          <div>
            <dt>Date of birth</dt>
            <dd>${escapeHtml(c.dateOfBirth)}</dd>
          </div>
          <div>
            <dt>IDV reference</dt>
            <dd><code>${escapeHtml(c.idvReference)}</code></dd>
          </div>
          <div>
            <dt>Started</dt>
            <dd title="${escapeHtml(c.startedAt)}">${relativeTime(c.startedAt)}</dd>
          </div>
          ${c.waitingSince ? `
          <div>
            <dt>Waiting since</dt>
            <dd title="${escapeHtml(c.waitingSince)}">${relativeTime(c.waitingSince)}</dd>
          </div>` : ''}
          ${c.escalationCount !== undefined ? `
          <div>
            <dt>Escalations</dt>
            <dd>${c.escalationCount}</dd>
          </div>` : ''}
          ${c.activatedAt ? `
          <div>
            <dt>Activated</dt>
            <dd title="${escapeHtml(c.activatedAt)}">${relativeTime(c.activatedAt)}</dd>
          </div>` : ''}
          ${c.declinedAt ? `
          <div>
            <dt>Declined</dt>
            <dd title="${escapeHtml(c.declinedAt)}">${relativeTime(c.declinedAt)}</dd>
          </div>` : ''}
          ${c.rejectedAt ? `
          <div>
            <dt>Rejected</dt>
            <dd title="${escapeHtml(c.rejectedAt)}">${relativeTime(c.rejectedAt)}</dd>
          </div>` : ''}
        </dl>
      </section>

      ${c.decision ? `
      <section class="case-decision">
        <h2>Recorded decision</h2>
        <p><strong>Reviewer:</strong> ${escapeHtml(c.decision.reviewerId)}</p>
        ${c.decision.notes ? `<p><strong>Notes:</strong> ${escapeHtml(c.decision.notes)}</p>` : ''}
      </section>` : ''}

      ${isWaiting ? `
      <section class="case-decision">
        <h2>Submit decision</h2>
        <form id="decision-form">
          <label>Notes (optional)
            <textarea name="notes" rows="3" placeholder="e.g. address verified against utility bill"></textarea>
          </label>
          <div class="actions">
            <button type="button" class="btn btn-approve" data-decision="Approve">Approve</button>
            <button type="button" class="btn btn-decline" data-decision="Decline">Decline</button>
          </div>
          <p class="reviewer-info">Submitting as <strong>officer-007</strong></p>
        </form>
      </section>` : ''}
    </article>
  `;

  if (isWaiting) {
    content.querySelectorAll('button[data-decision]').forEach(btn => {
      btn.addEventListener('click', () => handleDecision(c.customerId, btn.dataset.decision));
    });
  }
}

function handleDecision(customerId, decision) {
  const notes = document.querySelector('#decision-form textarea[name="notes"]')?.value || '';
  alert(
    `MOCK SUBMIT\n\n` +
    `Decision: ${decision}\n` +
    `Customer: ${customerId.slice(0, 8)}…\n` +
    `Reviewer: officer-007\n` +
    `Notes: ${notes || '(none)'}\n\n` +
    `In the real app this would POST to /customers/${customerId}/review.`
  );
}

function renderAudit() {
  const filter = document.getElementById('audit-filter').value;
  const terminal = mockCases.filter(c =>
    ['Active', 'Declined', 'Rejected'].includes(c.status) &&
    (!filter || c.status === filter)
  );

  terminal.sort((a, b) => {
    const aDecided = a.activatedAt || a.declinedAt || a.rejectedAt;
    const bDecided = b.activatedAt || b.declinedAt || b.rejectedAt;
    return new Date(bDecided) - new Date(aDecided);
  });

  const tbody = document.getElementById('audit-body');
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
      <td title="${escapeHtml(decidedAt)}">${relativeTime(decidedAt)}</td>
    `;
    tbody.appendChild(row);
  });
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

  // Update active tab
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

  // Update relative times every 10s so the queue feels live.
  setInterval(() => {
    if (location.hash.startsWith('#queue') || location.hash === '' || location.hash === '#') {
      renderQueue();
    }
  }, 10000);
});
