using Microsoft.EntityFrameworkCore;
using OnboardingDemo.Application.Activities;
using OnboardingDemo.Application.Data;
using OnboardingDemo.Application.Workflows;
using Temporalio.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddDbContext<OnboardingDbContext>(opt =>
    opt.UseNpgsql(builder.Configuration.GetConnectionString("onboarding")
        ?? throw new InvalidOperationException("ConnectionStrings:onboarding not configured.")));

var fakeIdvUrl = builder.Configuration["Services:FakeIdv:BaseUrl"]
    ?? throw new InvalidOperationException("Services:FakeIdv:BaseUrl not configured.");

builder.Services.AddHttpClient(OnboardingActivities.FakeIdvClientName, c =>
    c.BaseAddress = new Uri(fakeIdvUrl));

var slackComplianceUrl = builder.Configuration["Slack:ComplianceWebhookUrl"]
    ?? throw new InvalidOperationException("Slack:ComplianceWebhookUrl not configured.");

builder.Services.AddHttpClient(OnboardingActivities.SlackComplianceClientName, c =>
    c.BaseAddress = new Uri(slackComplianceUrl));

var slackEscalationUrl = builder.Configuration["Slack:EscalationWebhookUrl"]
    ?? throw new InvalidOperationException("Slack:EscalationWebhookUrl not configured.");

builder.Services.AddHttpClient(OnboardingActivities.SlackEscalationClientName, c =>
    c.BaseAddress = new Uri(slackEscalationUrl));

var temporalAddress = builder.Configuration["Temporal:Address"]
    ?? throw new InvalidOperationException("Temporal:Address not configured.");

builder.Services
    .AddHostedTemporalWorker(
        clientTargetHost: temporalAddress,
        clientNamespace: "default",
        taskQueue: "onboarding")
    .AddWorkflow<OnboardingWorkflow>()
    .AddScopedActivities<OnboardingActivities>();

var host = builder.Build();

var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("OnboardingDemo.Worker");

using (var scope = host.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<OnboardingDbContext>();
    logger.LogInformation("Applying database migrations...");
    await db.Database.MigrateAsync();
}

logger.LogInformation("Worker started. Temporal target: {Address}, task queue: onboarding", temporalAddress);

host.Run();
