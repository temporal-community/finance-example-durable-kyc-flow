using OnboardingDemo.Shared;

namespace OnboardingDemo.FakeIdv;

// Routing rules for the fake IDV provider. Pure function, extracted from Program.cs so it can
// be exercised in unit tests without standing up a Kestrel host.
public static class IdvRouter
{
    public static IdvResult Resolve(OnboardingRequest request, string? force)
    {
        if (IsValid(force)) return new IdvResult(force!);

        var name = request.FullName ?? string.Empty;
        if (name.StartsWith("Review", StringComparison.OrdinalIgnoreCase))
            return new IdvResult("NeedsReview");
        if (name.StartsWith("Reject", StringComparison.OrdinalIgnoreCase))
            return new IdvResult("Rejected");
        return new IdvResult("Approved");
    }

    private static bool IsValid(string? force) =>
        force is "Approved" or "NeedsReview" or "Rejected";
}
