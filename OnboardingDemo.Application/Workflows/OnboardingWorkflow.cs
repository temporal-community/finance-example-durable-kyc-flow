using OnboardingDemo.Application.Activities;
using OnboardingDemo.Shared;
using Temporalio.Common;
using Temporalio.Workflows;

namespace OnboardingDemo.Application.Workflows;

// [Workflow] registers this class with the worker as a workflow definition. Code inside
// must be deterministic: on replay (after a worker crash, deploy, or process restart),
// Temporal re-executes RunAsync from the top, feeding back the recorded results of every
// prior activity/timer/signal. Anything non-deterministic — DateTime.UtcNow, Guid.NewGuid,
// Task.Delay, random, direct I/O, threads — would diverge from history and fail the run.
// Use the Workflow.* helpers for time, sleep, randomness, side-effects instead.
// Docs: https://docs.temporal.io/workflows  |  https://docs.temporal.io/develop/dotnet/core-application
[Workflow]
public class OnboardingWorkflow
{
    private static readonly TimeSpan DefaultReviewTimeout = TimeSpan.FromHours(72);

    // These fields ARE the workflow's durable state. They aren't persisted directly —
    // Temporal reconstructs them by replaying history events (activity completions, signals,
    // timers) through this code. That's why mutations must only happen via deterministic
    // paths (activity results, signal handlers, Workflow.* APIs).
    private OnboardingStep _step = OnboardingStep.Submitted;
    private DateTime _startedAt;
    private DateTime? _waitingSince;
    private int _escalationCount;

    private ReviewDecision? _reviewDecision;

    // [WorkflowRun] marks the single entry point. Exactly one per workflow class.
    [WorkflowRun]
    public async Task<OnboardingResult> RunAsync(OnboardingRequest input)
    {
        // Workflow.UtcNow is the deterministic clock — on replay it returns the SAME value
        // it returned originally (recorded in history). Never use DateTime.UtcNow inside a
        // workflow. Same rule for Workflow.NewGuid, Workflow.Random, Workflow.DelayAsync.
        _startedAt = Workflow.UtcNow;

        // ActivityOptions per call site. Key knobs:
        //   * StartToCloseTimeout — max time one attempt may run before Temporal kills it
        //     and retries (per policy). The most commonly-set timeout; required if no
        //     ScheduleToCloseTimeout is set. Other timeout types (ScheduleToStart,
        //     ScheduleToClose, Heartbeat) cover queue-wait, total-deadline, and
        //     liveness for long activities respectively.
        //   * RetryPolicy — exponential backoff, applied automatically by the Temporal
        //     server between attempts. MaximumAttempts = 0 means unlimited.
        // Docs: https://docs.temporal.io/activities  |  https://docs.temporal.io/encyclopedia/retry-policies
        //
        // External IDV call: cap attempts so a hard-down third party surfaces as a workflow
        // failure rather than retrying silently forever.
        var verifyOptions = new ActivityOptions
        {
            StartToCloseTimeout = TimeSpan.FromSeconds(30),
            RetryPolicy = new RetryPolicy
            {
                InitialInterval = TimeSpan.FromSeconds(1),
                BackoffCoefficient = 2.0F,
                MaximumAttempts = 3,
            },
        };

        // Internal idempotent DB write: retry indefinitely. We control this DB, the upsert is
        // safe to repeat, and giving up permanently is worse than waiting through transient
        // Postgres trouble. MaximumAttempts = 0 means unlimited; MaximumInterval caps backoff.
        var dbWriteOptions = new ActivityOptions
        {
            StartToCloseTimeout = TimeSpan.FromSeconds(10),
            RetryPolicy = new RetryPolicy
            {
                InitialInterval = TimeSpan.FromSeconds(1),
                BackoffCoefficient = 2.0F,
                MaximumAttempts = 0,
                MaximumInterval = TimeSpan.FromMinutes(1),
            },
        };

        
        var notifyOptions = new ActivityOptions
        {
            StartToCloseTimeout = TimeSpan.FromSeconds(10),
            RetryPolicy = new RetryPolicy
            {
                InitialInterval = TimeSpan.FromSeconds(1),
                BackoffCoefficient = 2.0F,
                MaximumAttempts = 3,
            },
        };

        

        _step = OnboardingStep.Verifying;
        // ExecuteActivityAsync: schedules the activity on its task queue and durably awaits
        // the result. The workflow's "await" point is recorded in history — if the worker
        // dies mid-call, on replay this line resolves immediately with the persisted result
        // instead of re-running the activity. 
        var idv = await Workflow.ExecuteActivityAsync(
            (OnboardingActivities a) => a.VerifyIdentityAsync(input),
            verifyOptions);

        if (idv.Result == "Approved")
        {
            _step = OnboardingStep.Activating;
            await Workflow.ExecuteActivityAsync(
                (OnboardingActivities a) => a.ActivateCustomerAsync(
                    input.CustomerId, input.FullName, input.DateOfBirth, _startedAt),
                dbWriteOptions);

            _step = OnboardingStep.CompletedActive;
            return new OnboardingResult(input.CustomerId, "Active");
        }

        if (idv.Result == "NeedsReview")
        {
            _step = OnboardingStep.WaitingForReview;

            // Story 07: put the case into the read model immediately so the Compliance
            // Console queue lists it the moment it starts waiting (not just at terminal).
            await Workflow.ExecuteActivityAsync(
                (OnboardingActivities a) => a.RecordWaitingForReviewAsync(
                    input.CustomerId, input.FullName, input.DateOfBirth, _startedAt),
                dbWriteOptions);

            await Workflow.ExecuteActivityAsync(
                (OnboardingActivities a) => a.NotifyComplianceOfficerAsync(input.CustomerId, input.FullName),
                notifyOptions);

            // Race the signal against a durable timer (default 72h, parameterised for filming).
            // Each timeout fires an escalation and re-enters the wait, indefinitely, until the
            // ReviewCompleted signal finally arrives.
            //
            // WaitConditionAsync: suspends the workflow until either (a) the predicate over
            // workflow state evaluates true (re-checked when state changes, e.g. after a
            // signal handler mutates _reviewDecision), or (b) the durable timer fires. The
            // timer is server-side and survives worker restarts — a 72h wait costs nothing
            // while idle. Returns true if the predicate was satisfied, false on timeout.
            //
            var reviewTimeout = input.ReviewTimeout ?? DefaultReviewTimeout;
            _waitingSince = Workflow.UtcNow;

            while (_reviewDecision is null)
            {
                var signalled = await Workflow.WaitConditionAsync(
                    () => _reviewDecision is not null,
                    timeout: reviewTimeout);
                if (signalled) break;

                _escalationCount++;
                await Workflow.ExecuteActivityAsync(
                    (OnboardingActivities a) => a.EscalateAsync(input.CustomerId, input.FullName, _escalationCount),
                    notifyOptions);
            }

            _waitingSince = null;

            if (_reviewDecision!.Kind == ReviewDecisionKind.Approve)
            {
                _step = OnboardingStep.Activating;
                await Workflow.ExecuteActivityAsync(
                    (OnboardingActivities a) => a.ActivateCustomerAsync(
                        input.CustomerId, input.FullName, input.DateOfBirth, _startedAt),
                    dbWriteOptions);
                _step = OnboardingStep.CompletedActive;
                return new OnboardingResult(input.CustomerId, "Active");
            }

            _step = OnboardingStep.RecordingDecline;
            await Workflow.ExecuteActivityAsync(
                (OnboardingActivities a) => a.RecordDeclineAsync(
                    input.CustomerId, input.FullName, input.DateOfBirth, _startedAt, _reviewDecision!),
                dbWriteOptions);
            _step = OnboardingStep.CompletedDeclined;
            return new OnboardingResult(input.CustomerId, "Declined");
        }

        if (idv.Result == "Rejected")
        {
            // No compliance notify, no wait, no escalation. IDV's "Rejected" verdict is final.
            _step = OnboardingStep.RecordingRejection;
            await Workflow.ExecuteActivityAsync(
                (OnboardingActivities a) => a.RecordRejectionAsync(
                    input.CustomerId, input.FullName, input.DateOfBirth, _startedAt),
                dbWriteOptions);

            _step = OnboardingStep.CompletedRejected;
            return new OnboardingResult(input.CustomerId, "Rejected");
        }

        // An unhandled exception from a workflow becomes a WorkflowExecutionFailed event and
        // closes the run as Failed. Throw ApplicationFailureException with nonRetryable: true
        // (or use a known type marked non-retryable in RetryPolicy) if you want to bypass any
        // workflow-level retry policy on the parent; here there's no parent, so a plain
        // exception is fine.
        throw new InvalidOperationException(
            $"Unrecognised IDV result '{idv.Result}'. Expected Approved, NeedsReview, or Rejected.");
    }

    // [WorkflowSignal]: handler for an asynchronous, one-way message. The Temporal server
    // writes WorkflowExecutionSignaled to history before this runs, making delivery durable
    // and exactly-once. Keep handlers small and synchronous-feeling: do NOT call activities
    // here — mutate state and let RunAsync's WaitConditionAsync notice the change.
    // Docs: https://docs.temporal.io/develop/dotnet/message-passing
    //
    // Alternative: [WorkflowUpdate] — synchronous request/response with optional validator,
    // lets the caller block until the handler runs and returns a value. A natural fit for a
    // "submit review decision" API if you want the reviewer's HTTP call to confirm acceptance
    // (e.g. reject duplicate decisions). We use a signal because the API only needs to drop
    // the decision off; the reviewer doesn't wait for the workflow to finish processing it.
    [WorkflowSignal]
    public Task ReviewCompletedAsync(ReviewDecision decision)
    {
        _reviewDecision = decision;
        return Task.CompletedTask;
    }

    // [WorkflowQuery]: synchronous, read-only view into workflow state. Must not mutate
    // state, call activities, or await anything — queries are served from the current
    // in-memory state of an open workflow (and replayed against history for closed ones
    // within retention). Used by the Compliance Console / GET endpoint for live status.
    [WorkflowQuery]
    public OnboardingState GetState() =>
        new(_step, _startedAt, _waitingSince, _escalationCount);
}
