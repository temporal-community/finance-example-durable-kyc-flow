using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using OnboardingDemo.Application.Data;
using OnboardingDemo.Shared;
using Temporalio.Activities;

namespace OnboardingDemo.Application.Activities;

public class OnboardingActivities(
    IHttpClientFactory httpClientFactory,
    OnboardingDbContext db,
    ILogger<OnboardingActivities> logger)
{
    public const string FakeIdvClientName = "fakeidv";
    public const string SlackComplianceClientName = "slack-compliance";
    public const string SlackEscalationClientName = "slack-escalation";

    [Activity]
    public async Task<IdvResult> VerifyIdentityAsync(OnboardingRequest input)
    {
        logger.LogInformation("Verifying identity for {CustomerId}", input.CustomerId);

        var client = httpClientFactory.CreateClient(FakeIdvClientName);
        var response = await client.PostAsJsonAsync("/verify", input);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<IdvResult>()
            ?? throw new InvalidOperationException("FakeIdv returned an empty body.");

        logger.LogInformation("IDV result for {CustomerId}: {Result}", input.CustomerId, result.Result);
        return result;
    }

    [Activity]
    public async Task ActivateCustomerAsync(
        Guid customerId, string fullName, DateOnly dateOfBirth, DateTime startedAt)
    {
        logger.LogInformation("Activating customer {CustomerId}", customerId);

        var existing = await db.Customers.FindAsync(customerId);
        if (existing is null)
        {
            db.Customers.Add(new Customer
            {
                Id = customerId,
                FullName = fullName,
                DateOfBirth = dateOfBirth,
                Status = "Active",
                StartedAt = startedAt,
                ActivatedAt = DateTime.UtcNow,
            });
        }
        else
        {
            existing.Status = "Active";
            existing.ActivatedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync();
    }

    [Activity]
    public async Task RecordWaitingForReviewAsync(
        Guid customerId, string fullName, DateOnly dateOfBirth, DateTime startedAt)
    {
        // Story 07: makes the case appear in GET /customers (and therefore the Compliance
        // Console queue) as soon as the workflow enters the wait — without this, the row
        // wouldn't exist until a terminal activity (activate/decline/reject) created one.
        logger.LogInformation("Recording WaitingForReview state for {CustomerId}", customerId);

        var existing = await db.Customers.FindAsync(customerId);
        if (existing is null)
        {
            db.Customers.Add(new Customer
            {
                Id = customerId,
                FullName = fullName,
                DateOfBirth = dateOfBirth,
                Status = "WaitingForReview",
                StartedAt = startedAt,
            });
        }
        else
        {
            existing.Status = "WaitingForReview";
        }

        await db.SaveChangesAsync();
    }

    [Activity]
    public async Task NotifyComplianceOfficerAsync(Guid customerId, string fullName)
    {
        logger.LogInformation(
            "Notifying compliance via Slack for {CustomerId} ({FullName}).",
            customerId, fullName);

        var client = httpClientFactory.CreateClient(SlackComplianceClientName);
        var payload = new
        {
            text = $":mag: *Compliance review required*\nCustomer: *{fullName}*\nId: `{customerId}`\nAwaiting decision signal.",
        };
        var response = await client.PostAsJsonAsync((string?)null, payload);
        response.EnsureSuccessStatusCode();
    }

    [Activity]
    public async Task RecordRejectionAsync(
        Guid customerId, string fullName, DateOnly dateOfBirth, DateTime startedAt)
    {
        logger.LogInformation("Recording IDV rejection for {CustomerId}", customerId);

        var existing = await db.Customers.FindAsync(customerId);
        if (existing is null)
        {
            db.Customers.Add(new Customer
            {
                Id = customerId,
                FullName = fullName,
                DateOfBirth = dateOfBirth,
                Status = "Rejected",
                StartedAt = startedAt,
                ActivatedAt = null,
                RejectedAt = DateTime.UtcNow,
            });
        }
        else
        {
            existing.Status = "Rejected";
            existing.ActivatedAt = null;
            existing.RejectedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync();
    }

    [Activity]
    public async Task EscalateAsync(Guid customerId, string fullName, int escalationCount)
    {
        logger.LogWarning(
            "Escalation #{Count} for {CustomerId} ({FullName}) — review still outstanding.",
            escalationCount, customerId, fullName);

        var client = httpClientFactory.CreateClient(SlackEscalationClientName);
        var payload = new
        {
            text = $":rotating_light: *Escalation #{escalationCount}*\nCustomer: *{fullName}*\nId: `{customerId}`\nReview still outstanding.",
        };
        var response = await client.PostAsJsonAsync((string?)null, payload);
        response.EnsureSuccessStatusCode();
    }

    [Activity]
    public async Task RecordDeclineAsync(
        Guid customerId,
        string fullName,
        DateOnly dateOfBirth,
        DateTime startedAt,
        ReviewDecision decision)
    {
        logger.LogInformation(
            "Recording decline for {CustomerId} by {ReviewerId}: {Notes}",
            customerId, decision.ReviewerId, decision.Notes ?? "(no notes)");

        var existing = await db.Customers.FindAsync(customerId);
        if (existing is null)
        {
            db.Customers.Add(new Customer
            {
                Id = customerId,
                FullName = fullName,
                DateOfBirth = dateOfBirth,
                Status = "Declined",
                StartedAt = startedAt,
                ActivatedAt = null,
                DeclinedAt = DateTime.UtcNow,
            });
        }
        else
        {
            existing.Status = "Declined";
            existing.ActivatedAt = null;
            existing.DeclinedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync();
    }
}
