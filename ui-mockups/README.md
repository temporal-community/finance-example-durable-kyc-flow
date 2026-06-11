# Compliance Console — UI mockups

Static HTML/CSS/JS concept for the **Compliance Officer Console**. Hard-coded sample data; nothing here calls the API. The implementation plan for wiring this up lives at [`../../../../research/implementation-plans/financial-services/kyc-onboarding/07-compliance-ui.md`](../../../../research/implementation-plans/financial-services/kyc-onboarding/07-compliance-ui.md).

## How to view

Open `index.html` in any modern browser. No server needed — the JS uses no `fetch` calls; it just renders hard-coded mock cases.

```bash
open index.html       # macOS
xdg-open index.html   # Linux
start index.html      # Windows
```

## Three views

The console is hash-routed:

- `#queue` — cases currently `WaitingForReview`, sorted oldest-first. Click a row to drill in.
- `#case/{customerId}` — single-case detail with Approve / Decline controls (mock submit just shows an alert).
- `#audit` — table of every case in a terminal state (`Active` / `Declined` / `Rejected`), filterable.

## What the mock demonstrates

- The information hierarchy a compliance officer would actually want — *who*, *for how long*, *how many escalations*, and the decision controls on one screen.
- Visual treatment of status, including the amber-coloured "escalations active" badge that flags cases that have already passed at least one timeout.
- The audit view as a CQRS-style read against the terminal Postgres rows.

## What the mock does *not* yet exercise

- No `fetch` calls. The implementation will swap the `mockCases` array for `GET /customers` (queue + audit) and `GET /customers/{id}` (detail).
- No real submit. The Approve / Decline buttons show an alert with what the request would look like.
- Auto-refresh checkbox is present but the polling logic is rudimentary — the real implementation will poll `GET /customers?status=WaitingForReview` every N seconds.

## Files

- `index.html` — markup for all three views, hash-routed via `<section data-view="...">` blocks.
- `styles.css` — vanilla CSS with custom properties for the palette. No preprocessor.
- `app.js` — mock data, helpers, render functions, hash router. Single file, no module system.
