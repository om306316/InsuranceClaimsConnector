using ClaimsConnector.Api.Data;
using ClaimsConnector.Api.Models;
using ClaimsConnector.Api.Security;
using ClaimsConnector.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var dbPath = config["CLAIMS_DB_PATH"]
        ?? Path.Combine(AppContext.BaseDirectory, "claims_connector.db");
    return new ClaimsRepository($"Data Source={dbPath}");
});
builder.Services.AddSingleton<ClaimTriageService>();

var app = builder.Build();

app.UseMiddleware<ApiKeyMiddleware>();

app.MapGet("/health", () => Results.Ok(new
{
    status = "healthy",
    service = "ClaimsConnector.Api",
    timestampUtc = DateTime.UtcNow.ToString("O")
}));

app.MapPost("/api/v1/claims", (
    ClaimSubmissionRequest request,
    HttpContext httpContext,
    ClaimTriageService triageService) =>
{
    var idempotencyKey = httpContext.Request.Headers["Idempotency-Key"].FirstOrDefault();
    var (claim, error, isReplay) = triageService.SubmitClaim(request, idempotencyKey);
    if (error is not null)
        return Results.BadRequest(new { error });

    return isReplay
        ? Results.Ok(claim)
        : Results.Created($"/api/v1/claims/{claim!.ClaimId}", claim);
});

app.MapGet("/api/v1/claims/{claimId}", (string claimId, ClaimsRepository repo) =>
{
    var claim = repo.GetById(claimId);
    return claim is null
        ? Results.NotFound(new { error = $"Claim '{claimId}' not found." })
        : Results.Ok(claim);
});

app.MapGet("/api/v1/claims", (string? status, ClaimsRepository repo) =>
    Results.Ok(new { items = repo.ListClaims(status) }));

app.MapPost("/api/v1/claims/{claimId}/escalate", (
    string claimId,
    EscalateClaimRequest request,
    ClaimsRepository repo) =>
{
    if (string.IsNullOrWhiteSpace(request.Reason) || string.IsNullOrWhiteSpace(request.EscalatedBy))
        return Results.BadRequest(new { error = "Reason and EscalatedBy are required." });

    var updated = repo.EscalateClaim(claimId, request.Reason.Trim(), request.EscalatedBy.Trim());
    return updated is null
        ? Results.NotFound(new { error = $"Claim '{claimId}' not found." })
        : Results.Ok(updated);
});

app.Run();

public partial class Program;
