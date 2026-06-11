namespace OnboardingDemo.Shared;

public record CreateCustomerRequest(
    string FullName,
    DateOnly DateOfBirth,
    string IdvReference,
    // Optional, only meaningful for the NeedsReview path. Omitted in normal usage; set to a
    // small value (e.g. 30) for the on-camera escalation demo so the 72-hour default can be
    // compressed into seconds.
    int? ReviewTimeoutSeconds = null);
