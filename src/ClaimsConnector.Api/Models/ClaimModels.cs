namespace ClaimsConnector.Api.Models;

public sealed record ClaimSubmissionRequest(
    string PolicyNumber,
    string ClaimantName,
    string IncidentType,
    decimal ClaimAmount,
    string Description
);

public sealed record EscalateClaimRequest(
    string Reason,
    string EscalatedBy
);

public sealed record ClaimAuditEvent(
    long EventId,
    string ClaimId,
    string Action,
    string Actor,
    string Details,
    string CreatedAtUtc
);

public sealed record ClaimRecord(
    string ClaimId,
    string? IdempotencyKey,
    string PolicyNumber,
    string ClaimantName,
    string IncidentType,
    decimal ClaimAmount,
    string Description,
    string TriageRoute,
    string Status,
    int RiskScore,
    string CreatedAtUtc,
    string UpdatedAtUtc,
    IReadOnlyList<ClaimAuditEvent>? AuditEvents = null
);
