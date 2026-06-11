# KYC Onboarding with Temporal (.NET)

A .NET solution that models customer **KYC / onboarding** as a [Temporal](https://temporal.io) workflow: identity verification (ID&V), optional human review, automatic escalation of stalled reviews, and account activation.

It's a worked example of replacing the familiar `Status`-column + cron-reaper pattern with a single durable workflow that *is* the process. The workflow waits - for an external IDV provider, for a compliance officer's decision, for an escalation timer - without holding threads, polling a database, or losing state across restarts.

## What it demonstrates

- **Durable execution** - the workflow survives worker restarts, deploys, and crashes; in-flight state is reconstructed by replaying history.
- **Activities with tailored retry policies** - a flaky external IDV call caps its attempts; an idempotent internal DB write retries indefinitely.
- **Signals** - a compliance officer's Approve / Decline decision arrives as a `ReviewCompleted` signal that wakes a waiting workflow.
- **Queries** - live workflow state (`step`, `waitingSince`, `escalationCount`) is read straight from the running workflow, no extra storage.
- **Durable timers** - a review that goes unanswered escalates on a timer that costs nothing while idle and survives restarts.

## Quick start

You'll need:

- [.NET 10 SDK](https://dotnet.microsoft.com/download) (10.0.201 or later)
- A container runtime with `docker compose` (Docker Desktop, OrbStack, Podman, or Colima)
- The [Temporal CLI](https://docs.temporal.io/cli) on your `PATH`

### Docker Config
The Postgres credentials used by `docker-compose.yml` are read from an `.env` file that you will need to create. Copy the provided template and adjust the values as required:

```bash
cp .env.example .env
```

`.env.example` mirrors the structure the `.env` file must have:

```bash
POSTGRES_USER=postgres
POSTGRES_PASSWORD=postgres
POSTGRES_DB=onboarding
POSTGRES_PORT=5432
```

---

### API Project Config
The API project requires the same database credentials as suppled to Docker. Update the connection string in [`OnboardingDemo.Api/appsettings.Development.json`](OnboardingDemo.Api/appsettings.Development.json) with the values you set in `.env`.

---

### Worker Project Config
The Worker project requires the same database credentials as suppled to Docker. Update the connection string in [`OnboardingDemo.Worker/appsettings.Development.json`](OnboardingDemo.Worker/appsettings.Development.json) with the values you set in `.env`.

The worker will also send webhooks to Slack when:

1. An application needs a compliance officer to review
2. The review SLA is breached

To use this part of the solution you will need to create a webook app in Slack as [described here](https://docs.slack.dev/messaging/sending-messages-using-incoming-webhooks/) and populte the following configuraiton elements in [`OnboardingDemo.Worker/appsettings.Development.json`](OnboardingDemo.Worker/appsettings.Development.json) with the webhook endpoint urls:

- `ComplianceWebhookUrl`
- `EscalationWebhookUrl`

---

### Start up

Then start each of the four solution components in its own terminal:

```bash
# 1. Postgres (read model) - reads credentials from .env, runs in the background
docker compose up -d

# 2. Temporal dev server
temporal server start-dev --ip 0.0.0.0

# 3. Fake IDV provider
dotnet run --project OnboardingDemo.FakeIdv

# 4. Temporal worker (runs DB migrations on startup)
dotnet run --project OnboardingDemo.Worker

# 5. API + Compliance Console
dotnet run --project OnboardingDemo.Api
```

| Service | URL |
| --- | --- |
| Compliance Console / API | http://localhost:5000 |
| Fake IDV provider | http://localhost:5001 |
| Temporal Web UI | http://localhost:8233 |
| Temporal gRPC | localhost:7233 |
| Postgres | `localhost:5432` - user `postgres`, password `postgres`, db `onboarding` |

## How it works

A single workflow drives each customer from submission to a terminal state:

- **Approved** → activate the customer and finish.
- **NeedsReview** → record the case, notify compliance, then wait for a human decision. While waiting, a durable timer fires periodically and raises an escalation; the workflow keeps waiting until the `ReviewCompleted` signal arrives. The decision routes to Activate or Decline.
- **Rejected** → IDV's verdict is final: record it and finish, with no review and no wait.

The workflow logic lives in [`OnboardingWorkflow.cs`](OnboardingDemo.Application/Workflows/OnboardingWorkflow.cs), which is heavily commented to explain the Temporal concepts at each step.


## Try it out

1. Open the Temporl UI to view workflow activity: http://localhost:8233
2. Open the Compliance Console to action any Compliance officer requets (or this can be done via API as described below)

>[!NOTE]
> New KYC requests are raised directly by making calls to the API as describved below.

The API listens on `http://localhost:5000`. The Fake IDV provider routes by name so you can drive any path deterministically:

- a name starting with **`Review`** → `NeedsReview`
- a name starting with **`Reject`** → `Rejected`
- anything else → `Approved`

### 1. Happy path - auto-approved

```bash
curl -i -X POST http://localhost:5000/customers \
  -H "Content-Type: application/json" \
  -d '{ "fullName": "Alice Approver", "dateOfBirth": "1990-04-12", "idvReference": "IDV-001" }'
```

Expect `202 Accepted`. The workflow runs `VerifyIdentity` → `ActivateCustomer` and closes with `TerminalStatus: "Active"`. The Postgres `Customers` row has `Status = 'Active'` and `ActivatedAt` set.

### 2. Needs review → Approve

```bash
# Start the case - note the returned customerId
curl -i -X POST http://localhost:5000/customers \
  -H "Content-Type: application/json" \
  -d '{ "fullName": "Review Required Bob", "dateOfBirth": "1985-02-23", "idvReference": "IDV-002" }'
```

While the workflow waits, query its live state:

```bash
curl http://localhost:5000/customers/<customerId>
# { "step": "WaitingForReview", "startedAt": "...", "waitingSince": "...", "escalationCount": 0 }
```

You can also view the running workflow in the Temppral Web UI

Send the decision:

```bash
curl -i -X POST http://localhost:5000/customers/<customerId>/review \
  -H "Content-Type: application/json" \
  -d '{ "kind": "Approve", "reviewerId": "officer-007", "notes": "All clear" }'
```

Expect `204 No Content`. The workflow wakes, runs `ActivateCustomer`, and completes `Active`. Re-querying now reports `step: "CompletedActive"`.

### 3. Needs review → Decline

Same setup, different decision:

```bash
curl -i -X POST http://localhost:5000/customers \
  -H "Content-Type: application/json" \
  -d '{ "fullName": "Review Required Carol", "dateOfBirth": "1992-08-08", "idvReference": "IDV-003" }'

curl -i -X POST http://localhost:5000/customers/<customerId>/review \
  -H "Content-Type: application/json" \
  -d '{ "kind": "Decline", "reviewerId": "officer-007", "notes": "Address mismatch" }'
```

The workflow completes `Declined`; Postgres shows `Status = 'Declined'`, `ActivatedAt` null.

### 4. Rejected (IDV says no)

```bash
curl -i -X POST http://localhost:5000/customers \
  -H "Content-Type: application/json" \
  -d '{ "fullName": "Rejectable Dave", "dateOfBirth": "1980-06-15", "idvReference": "IDV-005" }'
```

The workflow runs `VerifyIdentity` → `RecordRejection` and closes `Rejected` - no notify, no wait, no escalation. Querying after completion returns `step: "CompletedRejected"`.

### 5. Escalation (timer-driven)

The review timeout defaults to 72 hours but is configurable per request via `reviewTimeoutSeconds`, so you can watch escalations fire in seconds:

```bash
curl -i -X POST http://localhost:5000/customers \
  -H "Content-Type: application/json" \
  -d '{ "fullName": "Review Required Dave", "dateOfBirth": "1988-11-30",
        "idvReference": "IDV-004", "reviewTimeoutSeconds": 30 }'
```

Wait ~35 seconds, then query:

```bash
curl http://localhost:5000/customers/<customerId>
# { ..., "step": "WaitingForReview", "escalationCount": 1 }
```

`escalationCount` increments every 30 seconds the case sits unanswered. In the Temporal Web UI you'll see alternating `TimerStarted` / `TimerFired` events and `ActivityTaskCompleted` events for the escalation. Send a `ReviewCompleted` signal at any point to close it out.

### Overriding IDV routing

The Fake IDV provider also accepts a `?force=` query parameter that overrides name-based routing - handy for driving multiple paths with the same name:

```
POST /verify?force=Approved
POST /verify?force=NeedsReview
POST /verify?force=Rejected
```

IDV is called by the worker, not by you directly. Routing logic lives in `IdvRouter` and is unit-tested independently.

### Inspecting the database

Connect any client (psql, DBeaver, pgAdmin) to `localhost:5432` as `postgres / postgres`, database `onboarding`:

```sql
SELECT id, "FullName", "Status", "ActivatedAt" FROM "Customers";
```

## API reference

| Method & path | Purpose |
| --- | --- |
| `POST /customers` | Start an onboarding workflow. Returns `202` with the `customerId`. |
| `GET /customers/{id}` | Query live workflow state (served by a Temporal query). |
| `GET /customers` | List cases for the Compliance Console. |
| `POST /customers/{id}/review` | Deliver an Approve / Decline decision via a signal. Returns `204`. |
| `GET /health` | API health check. |

The Fake IDV provider exposes `POST /verify` and `GET /health` on port 5001.

## Project layout

| Project | Role |
| --- | --- |
| `OnboardingDemo.Shared` | DTOs (`OnboardingRequest`, `OnboardingResult`, `IdvResult`, `CreateCustomerRequest`, …). |
| `OnboardingDemo.Application` | Business logic: `OnboardingWorkflow`, `OnboardingActivities`, `OnboardingDbContext`, the `Customer` entity, and EF Core migrations. |
| `OnboardingDemo.Api` | ASP.NET Core minimal API. Starts workflows, signals decisions, queries live state, lists cases, and serves the Compliance Console from `wwwroot/`. |
| `OnboardingDemo.Worker` | .NET Worker Service hosting the Temporal worker. Registers the workflow and activities and runs EF migrations on startup. |
| `OnboardingDemo.FakeIdv` | ASP.NET Core minimal API mocking an IDV provider. Routes by name or `?force=`. |
| `OnboardingDemo.Tests` | xUnit tests for the workflow and the IDV router. |

## Database

EF Core 10 with Npgsql. The worker runs `Database.MigrateAsync()` on startup, so the `Customers` table is created automatically against the Postgres container. Migrations live in `OnboardingDemo.Application/Data/Migrations/`. To add one:

```bash
cd OnboardingDemo.Application
dotnet ef migrations add <Name> -o Data/Migrations
```

A design-time factory (`OnboardingDbContextFactory`) handles the `dotnet ef` tooling without booting `Program.cs`.

## Tests

```bash
dotnet test
```

The workflow tests use Temporal's time-skipping test environment (`WorkflowEnvironment.StartTimeSkippingAsync`) with in-memory EF Core and a stubbed `IHttpClientFactory`, so they exercise every path - including multi-escalation timer behaviour - in virtual time without a running stack:

- `HappyPath_CallsActivitiesAndCompletesActive`
- `NeedsReview_Approve_QueriesReportWaitingThenActive`
- `NeedsReview_Decline_QueriesReportCompletedDeclined`
- `Rejected_CompletesRejectedWithoutNotifyOrWait`
- `NeedsReview_TimerFires_EscalationCountIncreasesBeforeSignal`
- `NeedsReview_TwoOrMoreEscalations_StillResolvesOnSignal`

Plus `IdvRouterTests` - a theory-driven set covering every `?force=` value, every name prefix, and invalid `?force=` values falling through to name routing.

## License

MIT - see [LICENSE](LICENSE).
```