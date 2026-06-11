using OnboardingDemo.FakeIdv;
using OnboardingDemo.Shared;

namespace OnboardingDemo.Tests;

public class IdvRouterTests
{
    [Theory]
    [InlineData("Approved")]
    [InlineData("NeedsReview")]
    [InlineData("Rejected")]
    public void ForceParam_OverridesNameBasedRouting(string force)
    {
        // Name would otherwise route to Approved.
        var request = NewRequest("Alice Approver");

        var result = IdvRouter.Resolve(request, force);

        Assert.Equal(force, result.Result);
    }

    [Theory]
    [InlineData("Alice Approver", "Approved")]
    [InlineData("Review Required Bob", "NeedsReview")]
    [InlineData("reviewable carol", "NeedsReview")]      // case-insensitive
    [InlineData("Rejectable Dave", "Rejected")]
    [InlineData("REJECT THIS", "Rejected")]              // case-insensitive
    [InlineData("Standard Customer", "Approved")]
    public void NameBasedRouting_MapsByPrefix(string fullName, string expected)
    {
        var request = NewRequest(fullName);

        var result = IdvRouter.Resolve(request, force: null);

        Assert.Equal(expected, result.Result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-result")]
    [InlineData("approved")]   // case-sensitive: lower-case "approved" is not valid
    public void InvalidForceValue_FallsThroughToNameRouting(string force)
    {
        var request = NewRequest("Review Required Bob");

        var result = IdvRouter.Resolve(request, force);

        Assert.Equal("NeedsReview", result.Result);
    }

    private static OnboardingRequest NewRequest(string fullName) =>
        new(Guid.NewGuid(), fullName, new DateOnly(1990, 1, 1), "IDV-TEST");
}
