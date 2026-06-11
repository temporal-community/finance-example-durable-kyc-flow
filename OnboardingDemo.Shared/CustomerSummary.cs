namespace OnboardingDemo.Shared;

// Response shape for GET /customers. Surface for the Compliance Console's queue + audit views.
// Live (WaitingSince, EscalationCount) is enriched from a Temporal query when the row is
// in WaitingForReview state; otherwise those fields are null/zero.
public record CustomerSummary(
    Guid CustomerId,
    string FullName,
    string Status,
    DateTime StartedAt,
    DateTime? WaitingSince,
    int EscalationCount,
    DateTime? ActivatedAt,
    DateTime? DeclinedAt,
    DateTime? RejectedAt);
