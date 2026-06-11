using System.Text.Json.Serialization;

namespace OnboardingDemo.Shared;

[JsonConverter(typeof(JsonStringEnumConverter<OnboardingStep>))]
public enum OnboardingStep
{
    Submitted,
    Verifying,
    WaitingForReview,
    Activating,
    RecordingDecline,
    RecordingRejection,
    CompletedActive,
    CompletedDeclined,
    CompletedRejected,
}

public record OnboardingState(
    OnboardingStep Step,
    DateTime StartedAt,
    DateTime? WaitingSince,
    int EscalationCount);
