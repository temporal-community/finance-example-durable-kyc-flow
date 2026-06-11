namespace OnboardingDemo.Application.Data;

public class Customer
{
    public Guid Id { get; set; }
    public string FullName { get; set; } = "";
    public DateOnly DateOfBirth { get; set; }
    public string Status { get; set; } = "";

    // Captured from the workflow's deterministic Workflow.UtcNow when the workflow started,
    // so the read-model fallback in GET /customers/{id} agrees with what the live query would
    // have returned.
    public DateTime StartedAt { get; set; }

    public DateTime? ActivatedAt { get; set; }

    public DateTime? DeclinedAt { get; set; }

    public DateTime? RejectedAt { get; set; }
}
