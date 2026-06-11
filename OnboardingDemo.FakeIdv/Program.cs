using OnboardingDemo.FakeIdv;
using OnboardingDemo.Shared;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHealthChecks();

var app = builder.Build();

app.MapHealthChecks("/health");

// Routing rules:
//   ?force=Approved|NeedsReview|Rejected → forced result (overrides name-based fallback)
//   FullName starts with "Review"        → NeedsReview
//   FullName starts with "Reject"        → Rejected
//   otherwise                            → Approved
app.MapPost("/verify",
    (OnboardingRequest request, [Microsoft.AspNetCore.Mvc.FromQuery] string? force) =>
        IdvRouter.Resolve(request, force));

app.Run();
