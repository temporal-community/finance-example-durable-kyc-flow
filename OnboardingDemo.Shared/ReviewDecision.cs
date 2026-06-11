using System.Text.Json.Serialization;

namespace OnboardingDemo.Shared;

// Serialise as name, not ordinal: keeps HTTP request bodies, Temporal payloads in the
// event history, and any future API response readable as "Approve" / "Decline".
[JsonConverter(typeof(JsonStringEnumConverter<ReviewDecisionKind>))]
public enum ReviewDecisionKind
{
    Approve,
    Decline,
}

public record ReviewDecision(
    ReviewDecisionKind Kind,
    string ReviewerId,
    string? Notes);
