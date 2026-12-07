using ClaimsConnector.Api.Data;
using ClaimsConnector.Api.Models;

namespace ClaimsConnector.Api.Services;

public sealed class ClaimTriageService(ClaimsRepository repository)
{
    private static readonly HashSet<string> AllowedIncidentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "AutoCollision", "GlassRepair", "HealthClaim", "HomeWaterDamage", "Theft"
    };

    public (ClaimRecord? Claim, string? ValidationError, bool IsReplay) SubmitClaim(
        ClaimSubmissionRequest request,
        string? idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(request.PolicyNumber) || request.PolicyNumber.Length < 6)
            return (null, "PolicyNumber must be at least 6 characters.", false);

        if (string.IsNullOrWhiteSpace(request.ClaimantName))
            return (null, "ClaimantName is required.", false);

        if (string.IsNullOrWhiteSpace(request.IncidentType) || !AllowedIncidentTypes.Contains(request.IncidentType))
            return (null, $"IncidentType must be one of: {string.Join(", ", AllowedIncidentTypes)}.", false);

        if (request.ClaimAmount <= 0 || request.ClaimAmount > 500_000m)
            return (null, "ClaimAmount must be greater than 0 and at most 500000.", false);

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var existing = repository.FindByIdempotencyKey(idempotencyKey.Trim());
            if (existing is not null)
                return (existing, null, true);
        }

        var (route, status, riskScore) = EvaluateTriage(request);
        var now = DateTime.UtcNow.ToString("O");
        var claim = new ClaimRecord(
            ClaimId: $"CLM-{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}",
            IdempotencyKey: string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim(),
            PolicyNumber: request.PolicyNumber.Trim().ToUpperInvariant(),
            ClaimantName: request.ClaimantName.Trim(),
            IncidentType: request.IncidentType.Trim(),
            ClaimAmount: request.ClaimAmount,
            Description: request.Description?.Trim() ?? string.Empty,
            TriageRoute: route,
            Status: status,
            RiskScore: riskScore,
            CreatedAtUtc: now,
            UpdatedAtUtc: now
        );

        repository.InsertClaim(
            claim,
            actor: "PowerPlatformConnector",
            auditDetails: $"Auto-triaged to {route} (riskScore={riskScore}, status={status})"
        );

        var saved = repository.GetById(claim.ClaimId);
        return (saved, null, false);
    }

    private static (string Route, string Status, int RiskScore) EvaluateTriage(ClaimSubmissionRequest request)
    {
        var score = 10;
        if (request.ClaimAmount > 10_000m) score += 45;
        else if (request.ClaimAmount > 1_500m) score += 20;

        if (string.Equals(request.IncidentType, "Theft", StringComparison.OrdinalIgnoreCase))
            score += 35;

        if (!string.IsNullOrWhiteSpace(request.Description) &&
            request.Description.Contains("urgent", StringComparison.OrdinalIgnoreCase))
            score += 10;

        if (score >= 70)
            return ("SpecialInvestigations", "Escalated", score);
        if (score >= 30)
            return ("AdjusterReview", "PendingReview", score);

        return ("AutoApprove", "Approved", score);
    }
}
