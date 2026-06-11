using Microsoft.EntityFrameworkCore;
using OnboardingDemo.Application.Data;
using OnboardingDemo.Application.Workflows;
using OnboardingDemo.Shared;
using Temporalio.Client;
using Temporalio.Exceptions;
using Temporalio.Extensions.Hosting;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<OnboardingDbContext>(opt =>
    opt.UseNpgsql(builder.Configuration.GetConnectionString("onboarding")
        ?? throw new InvalidOperationException("ConnectionStrings:onboarding not configured.")));

builder.Services.AddHealthChecks();

var temporalAddress = builder.Configuration["Temporal:Address"]
    ?? throw new InvalidOperationException("Temporal:Address not configured.");

builder.Services.AddTemporalClient(opts =>
{
    opts.TargetHost = temporalAddress;
    opts.Namespace = "default";
});

var app = builder.Build();

// Serve the Compliance Console from wwwroot/index.html at the API root.
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapHealthChecks("/health");

app.MapPost("/customers", async (CreateCustomerRequest body, ITemporalClient temporal) =>
{
    var customerId = Guid.NewGuid();
    var workflowId = $"customer-{customerId}";
    var reviewTimeout = body.ReviewTimeoutSeconds is { } s
        ? TimeSpan.FromSeconds(s)
        : (TimeSpan?)null;
    var input = new OnboardingRequest(
        customerId,
        body.FullName,
        body.DateOfBirth,
        body.IdvReference,
        reviewTimeout);

    // StartWorkflowAsync: enqueues the workflow on the task queue and returns as soon as
    // Temporal has persisted the start event. The awaited Task completes when the workflow
    // has been *started* — not when it finishes. We use it here because onboarding can pause
    // for human review (potentially hours), and the HTTP caller should not be held open that
    // long; instead we respond 202 Accepted with the workflow id so the client can poll/signal.
    //
    // Contrast with ExecuteWorkflowAsync: that overload starts the workflow AND awaits its
    // result in one call (equivalent to StartWorkflowAsync followed by handle.GetResultAsync()).
    // It blocks the caller until the workflow returns, throws, is cancelled, or times out —
    // suitable for short, request-scoped workflows, but a poor fit for long-running flows
    // like this one where we want fire-and-forget semantics from the API boundary.
    await temporal.StartWorkflowAsync(
        (OnboardingWorkflow wf) => wf.RunAsync(input),
        new WorkflowOptions(workflowId, "onboarding"));

    return Results.Accepted(
        $"/customers/{customerId}",
        new { CustomerId = customerId, WorkflowId = workflowId });
});

// Human-in-the-loop endpoint: a reviewer's accept/reject decision is delivered to the
// already-running OnboardingWorkflow instance for this customer.
app.MapPost("/customers/{customerId:guid}/review",
    async (Guid customerId, ReviewDecision decision, ITemporalClient temporal) =>
    {
        // GetWorkflowHandle: a lightweight, client-side reference to a workflow execution
        // identified by its WorkflowId. No RPC is made here — the handle is just a typed
        // proxy. The existence of the underlying workflow is not verified until the first
        // operation (signal/query/describe) is issued against it.
        //
        // We omit the RunId, so the handle targets the *current* run for this WorkflowId.
        // That matters if the workflow has used ContinueAsNew or has been retried: the
        // signal is routed to whichever run is currently open.
        var handle = temporal.GetWorkflowHandle<OnboardingWorkflow>($"customer-{customerId}");
        try
        {
            // SignalAsync: delivers an asynchronous, one-way message to the running workflow.
            // Semantics:
            //   * Durable — Temporal writes a WorkflowExecutionSignaled event to history
            //     before the call returns, so the signal survives worker crashes and is
            //     guaranteed to be processed exactly once by the workflow.
            //   * Non-blocking — the awaited Task completes once the signal is *accepted*
            //     by the Temporal service, NOT when the workflow handler runs. The HTTP
            //     caller therefore returns immediately even if the workflow is mid-activity.
            //   * Type-safe — the lambda binds to OnboardingWorkflow.ReviewCompletedAsync,
            //     which must be decorated with [WorkflowSignal] on the workflow class.
            //     The .NET SDK serializes `decision` and routes it to that handler.
            //
            // Contrast with QueryAsync (read-only, synchronous, no history event) and with
            // UpdateAsync (synchronous request/response that *can* mutate state and waits
            // for the handler to complete or validate).
            await handle.SignalAsync(wf => wf.ReviewCompletedAsync(decision));
            return Results.NoContent();
        }
        catch (RpcException ex) when (ex.Code == RpcException.StatusCode.NotFound)
        {
            // NotFound here means Temporal has no workflow execution with this WorkflowId
            // (never started, or already closed and aged out of visibility retention).
            // Signals cannot be delivered to closed workflows — there is no handler to run.
            return Results.NotFound(new { customerId, message = "No in-flight workflow found for this customer." });
        }
    });

app.MapGet("/customers/{customerId:guid}",
    async (Guid customerId, ITemporalClient temporal, OnboardingDbContext db) =>
    {
        // Try the live workflow first. Works for both running and recently-closed workflows
        // (Temporal serves queries against the in-memory state while history is still around).
        var handle = temporal.GetWorkflowHandle<OnboardingWorkflow>($"customer-{customerId}");
        try
        {
            var state = await handle.QueryAsync(wf => wf.GetState());
            return Results.Ok(state);
        }
        catch (RpcException ex) when (ex.Code == RpcException.StatusCode.NotFound)
        {
            // Workflow doesn't exist (or its history has been purged). Fall back to the
            // read model — that gives us a terminal answer for any customer who ever
            // reached an Activate / Decline step.
            var customer = await db.Customers.FindAsync(customerId);
            if (customer is null) return Results.NotFound(new { customerId });

            var step = customer.Status switch
            {
                "Active" => OnboardingStep.CompletedActive,
                "Declined" => OnboardingStep.CompletedDeclined,
                "Rejected" => OnboardingStep.CompletedRejected,
                _ => OnboardingStep.Submitted, // Defensive; an unknown status would be a bug.
            };
            return Results.Ok(new OnboardingState(step, customer.StartedAt, WaitingSince: null, EscalationCount: 0));
        }
    });

// List endpoint feeds the Compliance Console queue + audit views. Reads Postgres for the
// roster; for each WaitingForReview row also issues a Temporal query to enrich with live
// WaitingSince + EscalationCount. The N+1 query pattern is fine at demo scale.
app.MapGet("/customers", async (
    string? status,
    ITemporalClient temporal,
    OnboardingDbContext db) =>
{
    IQueryable<Customer> query = db.Customers;
    if (!string.IsNullOrWhiteSpace(status))
    {
        var allowed = status
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
        query = query.Where(c => allowed.Contains(c.Status));
    }

    var rows = await query.OrderByDescending(c => c.StartedAt).ToListAsync();

    var summaries = new List<CustomerSummary>(rows.Count);
    foreach (var c in rows)
    {
        DateTime? waitingSince = null;
        var escalationCount = 0;

        if (c.Status == "WaitingForReview")
        {
            try
            {
                var live = await temporal
                    .GetWorkflowHandle<OnboardingWorkflow>($"customer-{c.Id}")
                    .QueryAsync(wf => wf.GetState());
                waitingSince = live.WaitingSince;
                escalationCount = live.EscalationCount;
            }
            catch
            {
                // Workflow gone / unqueryable — fall through with defaults.
            }
        }

        summaries.Add(new CustomerSummary(
            c.Id,
            c.FullName,
            c.Status,
            c.StartedAt,
            waitingSince,
            escalationCount,
            c.ActivatedAt,
            c.DeclinedAt,
            c.RejectedAt));
    }

    return Results.Ok(summaries);
});

app.Run();
