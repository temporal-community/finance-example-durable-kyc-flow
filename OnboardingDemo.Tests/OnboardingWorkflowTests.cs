using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using OnboardingDemo.Application.Activities;
using OnboardingDemo.Application.Data;
using OnboardingDemo.Application.Workflows;
using OnboardingDemo.Shared;
using Temporalio.Client;
using Temporalio.Testing;
using Temporalio.Worker;

namespace OnboardingDemo.Tests;

public class OnboardingWorkflowTests
{
    private const string TaskQueue = "onboarding-test";

    [Fact]
    public async Task HappyPath_CallsActivitiesAndCompletesActive()
    {
        await using var harness = await TestHarness.CreateAsync(idvResult: "Approved");

        var input = NewRequest("Alice Approver");

        var (result, terminalState) = await harness.RunAsync(input, async handle =>
        {
            var r = await handle.GetResultAsync();
            var s = await handle.QueryAsync(wf => wf.GetState());
            return (r, s);
        });

        Assert.Equal("Active", result.TerminalStatus);
        Assert.Equal(OnboardingStep.CompletedActive, terminalState.Step);
        Assert.Null(terminalState.WaitingSince);

        var customer = await harness.Db.Customers.FindAsync(input.CustomerId);
        Assert.NotNull(customer);
        Assert.Equal("Active", customer!.Status);
        Assert.NotNull(customer.ActivatedAt);
        Assert.NotEqual(default, customer.StartedAt);
    }

    [Fact]
    public async Task NeedsReview_Approve_QueriesReportWaitingThenActive()
    {
        await using var harness = await TestHarness.CreateAsync(idvResult: "NeedsReview");

        var input = NewRequest("Review Required Bob");
        var decision = new ReviewDecision(ReviewDecisionKind.Approve, "officer-007", "All clear");

        var (result, waitingState, terminalState) = await harness.RunAsync(input, async handle =>
        {
            var ws = await PollUntilStepAsync(handle, OnboardingStep.WaitingForReview);
            await handle.SignalAsync(wf => wf.ReviewCompletedAsync(decision));
            var r = await handle.GetResultAsync();
            var ts = await handle.QueryAsync(wf => wf.GetState());
            return (r, ws, ts);
        });

        // During the wait
        Assert.Equal(OnboardingStep.WaitingForReview, waitingState.Step);
        Assert.NotNull(waitingState.WaitingSince);
        Assert.Equal(0, waitingState.EscalationCount);
        Assert.NotEqual(default, waitingState.StartedAt);

        // After completion
        Assert.Equal("Active", result.TerminalStatus);
        Assert.Equal(OnboardingStep.CompletedActive, terminalState.Step);
        Assert.Null(terminalState.WaitingSince);

        var customer = await harness.Db.Customers.FindAsync(input.CustomerId);
        Assert.NotNull(customer);
        Assert.Equal("Active", customer!.Status);
        Assert.NotNull(customer.ActivatedAt);
        Assert.NotEqual(default, customer.StartedAt);
    }

    [Fact]
    public async Task NeedsReview_Decline_QueriesReportCompletedDeclined()
    {
        await using var harness = await TestHarness.CreateAsync(idvResult: "NeedsReview");

        var input = NewRequest("Review Required Carol");
        var decision = new ReviewDecision(ReviewDecisionKind.Decline, "officer-007", "Address mismatch");

        var (result, terminalState) = await harness.RunAsync(input, async handle =>
        {
            await PollUntilStepAsync(handle, OnboardingStep.WaitingForReview);
            await handle.SignalAsync(wf => wf.ReviewCompletedAsync(decision));
            var r = await handle.GetResultAsync();
            var s = await handle.QueryAsync(wf => wf.GetState());
            return (r, s);
        });

        Assert.Equal("Declined", result.TerminalStatus);
        Assert.Equal(OnboardingStep.CompletedDeclined, terminalState.Step);
        Assert.Null(terminalState.WaitingSince);

        var customer = await harness.Db.Customers.FindAsync(input.CustomerId);
        Assert.NotNull(customer);
        Assert.Equal("Declined", customer!.Status);
        Assert.Null(customer.ActivatedAt);
        Assert.NotNull(customer.DeclinedAt);
        Assert.NotEqual(default, customer.StartedAt);
    }

    [Fact]
    public async Task NeedsReview_PopulatesReadModelRowWhileWaiting()
    {
        // Story 07: the Compliance Console queue lists rows from Postgres, so the workflow
        // must write a Customer row when it enters the wait — not only at terminal.
        await using var harness = await TestHarness.CreateAsync(idvResult: "NeedsReview");

        var input = NewRequest("Review Required Frank");

        var midWaitStatus = await harness.RunAsync(input, async handle =>
        {
            await PollUntilStepAsync(handle, OnboardingStep.WaitingForReview);

            // The DB row should exist with Status = "WaitingForReview" before any signal.
            var customer = await harness.Db.Customers.FindAsync(input.CustomerId);
            Assert.NotNull(customer);
            var status = customer!.Status;

            await handle.SignalAsync(wf => wf.ReviewCompletedAsync(
                new ReviewDecision(ReviewDecisionKind.Approve, "officer-007", null)));
            await handle.GetResultAsync();
            return status;
        });

        Assert.Equal("WaitingForReview", midWaitStatus);

        // And it transitions cleanly to Active after the signal.
        var customer = await harness.Db.Customers.FindAsync(input.CustomerId);
        Assert.Equal("Active", customer!.Status);
    }

    [Fact]
    public async Task Rejected_CompletesRejectedWithoutNotifyOrWait()
    {
        await using var harness = await TestHarness.CreateAsync(idvResult: "Rejected");

        var input = NewRequest("Rejectable Carol");

        var (result, terminalState) = await harness.RunAsync(input, async handle =>
        {
            var r = await handle.GetResultAsync();
            var s = await handle.QueryAsync(wf => wf.GetState());
            return (r, s);
        });

        Assert.Equal("Rejected", result.TerminalStatus);
        Assert.Equal(OnboardingStep.CompletedRejected, terminalState.Step);
        Assert.Null(terminalState.WaitingSince);
        Assert.Equal(0, terminalState.EscalationCount);

        var customer = await harness.Db.Customers.FindAsync(input.CustomerId);
        Assert.NotNull(customer);
        Assert.Equal("Rejected", customer!.Status);
        Assert.Null(customer.ActivatedAt);
        Assert.NotNull(customer.RejectedAt);
        Assert.NotEqual(default, customer.StartedAt);
    }

    [Fact]
    public async Task NeedsReview_TimerFires_EscalationCountIncreasesBeforeSignal()
    {
        await using var harness = await TestHarness.CreateAsync(idvResult: "NeedsReview");

        var input = NewRequest("Review Required Dave") with
        {
            ReviewTimeout = TimeSpan.FromSeconds(30),
        };

        var (result, midState, terminalState) = await harness.RunAsync(input, async handle =>
        {
            // Wait for the workflow to reach the wait. Auto-skip won't help here — the workflow
            // hasn't reached the timeout yet.
            await PollUntilStepAsync(handle, OnboardingStep.WaitingForReview);

            // Explicitly advance virtual time past one review-timeout. This fires the timer,
            // the worker handles it, EscalateAsync runs, the workflow re-enters the wait.
            await harness.SkipTimeAsync(TimeSpan.FromSeconds(31));

            // The worker needs a tick of real time to process the timer-fired event and run
            // the activity. Poll briefly for the count to update.
            var mid = await PollUntilEscalationAsync(handle, atLeast: 1);

            await handle.SignalAsync(wf => wf.ReviewCompletedAsync(
                new ReviewDecision(ReviewDecisionKind.Approve, "officer-007", "Late approval")));

            var r = await handle.GetResultAsync();
            var ts = await handle.QueryAsync(wf => wf.GetState());
            return (r, mid, ts);
        });

        Assert.True(midState.EscalationCount >= 1,
            $"Expected at least 1 escalation, observed {midState.EscalationCount}.");
        Assert.Equal(OnboardingStep.WaitingForReview, midState.Step);
        Assert.NotNull(midState.WaitingSince);
        Assert.Equal("Active", result.TerminalStatus);
        Assert.Equal(OnboardingStep.CompletedActive, terminalState.Step);
        Assert.True(terminalState.EscalationCount >= midState.EscalationCount);
    }

    [Fact]
    public async Task NeedsReview_TwoOrMoreEscalations_StillResolvesOnSignal()
    {
        await using var harness = await TestHarness.CreateAsync(idvResult: "NeedsReview");

        var input = NewRequest("Review Required Eve") with
        {
            ReviewTimeout = TimeSpan.FromSeconds(30),
        };

        var (result, terminalState) = await harness.RunAsync(input, async handle =>
        {
            await PollUntilStepAsync(handle, OnboardingStep.WaitingForReview);

            // Two timeouts' worth of virtual time → expect two escalations.
            await harness.SkipTimeAsync(TimeSpan.FromSeconds(61));
            await PollUntilEscalationAsync(handle, atLeast: 2);

            await handle.SignalAsync(wf => wf.ReviewCompletedAsync(
                new ReviewDecision(ReviewDecisionKind.Decline, "officer-007", "Documents inconsistent")));

            var r = await handle.GetResultAsync();
            var ts = await handle.QueryAsync(wf => wf.GetState());
            return (r, ts);
        });

        Assert.Equal("Declined", result.TerminalStatus);
        Assert.Equal(OnboardingStep.CompletedDeclined, terminalState.Step);
        Assert.True(terminalState.EscalationCount >= 2);
    }

    private static async Task<OnboardingState> PollUntilStepAsync(
        WorkflowHandle<OnboardingWorkflow, OnboardingResult> handle, OnboardingStep target)
    {
        for (var i = 0; i < 100; i++)
        {
            try
            {
                var state = await handle.QueryAsync(wf => wf.GetState());
                if (state.Step == target) return state;
            }
            catch
            {
                // Workflow may not be ready to serve queries yet — keep polling.
            }
            await Task.Delay(50);
        }
        throw new TimeoutException($"Workflow never reached step {target} within poll budget.");
    }

    private static async Task<OnboardingState> PollUntilEscalationAsync(
        WorkflowHandle<OnboardingWorkflow, OnboardingResult> handle, int atLeast)
    {
        for (var i = 0; i < 200; i++)
        {
            try
            {
                var state = await handle.QueryAsync(wf => wf.GetState());
                if (state.EscalationCount >= atLeast) return state;
            }
            catch
            {
                // Query not ready yet — keep polling.
            }
            await Task.Delay(50);
        }
        throw new TimeoutException($"Workflow never reached EscalationCount >= {atLeast} within poll budget.");
    }

    private static OnboardingRequest NewRequest(string name) =>
        new(
            CustomerId: Guid.NewGuid(),
            FullName: name,
            DateOfBirth: new DateOnly(1990, 1, 1),
            IdvReference: "IDV-TEST-001");

    private sealed class TestHarness : IAsyncDisposable
    {
        private readonly WorkflowEnvironment _env;
        private readonly OnboardingDbContext _db;
        private readonly TemporalWorker _worker;

        private TestHarness(WorkflowEnvironment env, OnboardingDbContext db, TemporalWorker worker)
        {
            _env = env;
            _db = db;
            _worker = worker;
        }

        public OnboardingDbContext Db => _db;

        public Task SkipTimeAsync(TimeSpan delta)
        {
            // The time-skipping env exposes its underlying TestService client for explicit
            // virtual-clock control. Avoids racing auto-skip against polling queries.
            return _env.DelayAsync(delta);
        }

        public static async Task<TestHarness> CreateAsync(string idvResult)
        {
            var env = await WorkflowEnvironment.StartTimeSkippingAsync();

            var db = new OnboardingDbContext(
                new DbContextOptionsBuilder<OnboardingDbContext>()
                    .UseInMemoryDatabase($"test-{Guid.NewGuid()}")
                    .Options);

            var activities = new OnboardingActivities(
                new StubHttpClientFactory(new IdvResult(idvResult)),
                db,
                NullLogger<OnboardingActivities>.Instance);

            var worker = new TemporalWorker(
                env.Client,
                new TemporalWorkerOptions(TaskQueue)
                    .AddWorkflow<OnboardingWorkflow>()
                    .AddAllActivities(activities));

            return new TestHarness(env, db, worker);
        }

        public Task<TResult> RunAsync<TResult>(
            OnboardingRequest input,
            Func<WorkflowHandle<OnboardingWorkflow, OnboardingResult>, Task<TResult>> body) =>
            _worker.ExecuteAsync(async () =>
            {
                var handle = await _env.Client.StartWorkflowAsync(
                    (OnboardingWorkflow wf) => wf.RunAsync(input),
                    new WorkflowOptions($"customer-{input.CustomerId}", TaskQueue));

                return await body(handle);
            });

        public async ValueTask DisposeAsync()
        {
            _worker.Dispose();
            await _db.DisposeAsync();
            await _env.DisposeAsync();
        }
    }
}
