namespace OnboardingDemo.Shared;

public record OnboardingRequest(
    Guid CustomerId,
    string FullName,
    DateOnly DateOfBirth,
    string IdvReference,
    // When the workflow enters NeedsReview, it waits up to this long for a ReviewCompleted
    // signal before firing the EscalateAsync activity and re-entering the wait.
    // Null means use the workflow's default (72 hours). Set to a small value (e.g. 30 seconds)
    // for filming so the escalation is demonstrable in real time.
    TimeSpan? ReviewTimeout = null);
