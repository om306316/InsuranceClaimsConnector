using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClaimsConnector.Api.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ClaimsConnector.Tests;

public sealed class ClaimsConnectorTests : IDisposable
{
    private readonly string _tempDbPath;
    private readonly WebApplicationFactory<Program> _factory;
    private const string TestApiKey = "test-connector-key-123";

    public ClaimsConnectorTests()
    {
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"claims_test_{Guid.NewGuid():N}.db");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["CLAIMS_DB_PATH"] = _tempDbPath,
                    ["CLAIMS_API_KEY"] = TestApiKey
                });
            });
        });
    }

    private HttpClient CreateAuthorizedClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-API-Key", TestApiKey);
        return client;
    }

    [Fact]
    public async Task HealthEndpoint_AllowsAnonymousAccess()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ClaimsEndpoint_RejectsMissingOrInvalidApiKey()
    {
        var client = _factory.CreateClient();
        var missingKeyResp = await client.GetAsync("/api/v1/claims");
        Assert.Equal(HttpStatusCode.Unauthorized, missingKeyResp.StatusCode);

        client.DefaultRequestHeaders.Add("X-API-Key", "wrong-key");
        var wrongKeyResp = await client.GetAsync("/api/v1/claims");
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKeyResp.StatusCode);
    }

    [Fact]
    public async Task SubmitClaim_AutoApprovesLowRiskAndRecordsSqlAuditTrail()
    {
        var client = CreateAuthorizedClient();
        var req = new ClaimSubmissionRequest(
            PolicyNumber: "POL-100234",
            ClaimantName: "Aarav Sharma",
            IncidentType: "GlassRepair",
            ClaimAmount: 450m,
            Description: "Windshield chip repair"
        );

        var postResp = await client.PostAsJsonAsync("/api/v1/claims", req);
        Assert.Equal(HttpStatusCode.Created, postResp.StatusCode);

        var created = await postResp.Content.ReadFromJsonAsync<ClaimRecord>();
        Assert.NotNull(created);
        Assert.Equal("AutoApprove", created!.TriageRoute);
        Assert.Equal("Approved", created.Status);
        Assert.NotNull(created.AuditEvents);
        Assert.Single(created.AuditEvents!);
        Assert.Equal("SUBMITTED", created.AuditEvents![0].Action);
    }

    [Fact]
    public async Task SubmitClaim_EscalatesHighAmountTheftClaim()
    {
        var client = CreateAuthorizedClient();
        var req = new ClaimSubmissionRequest(
            PolicyNumber: "POL-998877",
            ClaimantName: "Priya Nair",
            IncidentType: "Theft",
            ClaimAmount: 25000m,
            Description: "Vehicle theft reported overnight"
        );

        var postResp = await client.PostAsJsonAsync("/api/v1/claims", req);
        Assert.Equal(HttpStatusCode.Created, postResp.StatusCode);

        var created = await postResp.Content.ReadFromJsonAsync<ClaimRecord>();
        Assert.NotNull(created);
        Assert.Equal("SpecialInvestigations", created!.TriageRoute);
        Assert.Equal("Escalated", created.Status);
        Assert.True(created.RiskScore >= 70);
    }

    [Fact]
    public async Task SubmitClaim_IdempotencyKeyPreventsDuplicateRecords()
    {
        var client = CreateAuthorizedClient();
        var req = new ClaimSubmissionRequest(
            PolicyNumber: "POL-555111",
            ClaimantName: "Rohan Verma",
            IncidentType: "AutoCollision",
            ClaimAmount: 3200m,
            Description: "Rear bumper collision"
        );

        using var firstMsg = new HttpRequestMessage(HttpMethod.Post, "/api/v1/claims")
        {
            Content = JsonContent.Create(req)
        };
        firstMsg.Headers.Add("Idempotency-Key", "flow-run-001");
        var firstResp = await client.SendAsync(firstMsg);
        Assert.Equal(HttpStatusCode.Created, firstResp.StatusCode);
        var firstClaim = await firstResp.Content.ReadFromJsonAsync<ClaimRecord>();

        using var replayMsg = new HttpRequestMessage(HttpMethod.Post, "/api/v1/claims")
        {
            Content = JsonContent.Create(req)
        };
        replayMsg.Headers.Add("Idempotency-Key", "flow-run-001");
        var replayResp = await client.SendAsync(replayMsg);
        Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
        var replayClaim = await replayResp.Content.ReadFromJsonAsync<ClaimRecord>();

        Assert.Equal(firstClaim!.ClaimId, replayClaim!.ClaimId);
    }

    [Fact]
    public async Task EscalateClaim_UpdatesStatusAndAppendsAuditEvent()
    {
        var client = CreateAuthorizedClient();
        var submitResp = await client.PostAsJsonAsync("/api/v1/claims", new ClaimSubmissionRequest(
            PolicyNumber: "POL-777222",
            ClaimantName: "Neha Gupta",
            IncidentType: "HealthClaim",
            ClaimAmount: 2400m,
            Description: "Outpatient claim review"
        ));
        var created = await submitResp.Content.ReadFromJsonAsync<ClaimRecord>();

        var escResp = await client.PostAsJsonAsync(
            $"/api/v1/claims/{created!.ClaimId}/escalate",
            new EscalateClaimRequest("Inconsistent invoice dates", "CopilotStudioAgent")
        );
        Assert.Equal(HttpStatusCode.OK, escResp.StatusCode);

        var escalated = await escResp.Content.ReadFromJsonAsync<ClaimRecord>();
        Assert.Equal("Escalated", escalated!.Status);
        Assert.Equal("SpecialInvestigations", escalated.TriageRoute);
        Assert.Equal(2, escalated.AuditEvents!.Count);
        Assert.Equal("ESCALATED", escalated.AuditEvents[1].Action);
    }

    [Fact]
    public void PowerPlatformArtifacts_AreValidJsonAndAlignedWithApiOperations()
    {
        var repoRoot = FindRepoRoot();
        var swaggerPath = Path.Combine(repoRoot, "power-platform", "connector", "apiDefinition.swagger.json");
        var propsPath = Path.Combine(repoRoot, "power-platform", "connector", "apiProperties.json");
        var flowPath = Path.Combine(repoRoot, "power-platform", "flows", "claim-intake-triage-flow.json");
        var agentPath = Path.Combine(repoRoot, "power-platform", "copilot-studio", "claims-triage-agent-manifest.json");

        using var swagger = JsonDocument.Parse(File.ReadAllText(swaggerPath));
        using var props = JsonDocument.Parse(File.ReadAllText(propsPath));
        using var flow = JsonDocument.Parse(File.ReadAllText(flowPath));
        using var agent = JsonDocument.Parse(File.ReadAllText(agentPath));

        Assert.Equal("2.0", swagger.RootElement.GetProperty("swagger").GetString());
        var paths = swagger.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/claims", out _));
        Assert.True(paths.TryGetProperty("/api/v1/claims/{claimId}", out _));
        Assert.True(paths.TryGetProperty("/api/v1/claims/{claimId}/escalate", out _));

        Assert.True(props.RootElement.GetProperty("properties").TryGetProperty("connectionParameters", out _));
        Assert.Equal(
            "SubmitClaim",
            flow.RootElement.GetProperty("actions")
                .GetProperty("Submit_Claim_Via_Custom_Connector")
                .GetProperty("inputs")
                .GetProperty("host")
                .GetProperty("operationId")
                .GetString()
        );

        var agentOps = agent.RootElement.GetProperty("actions")
            .EnumerateArray()
            .Select(a => a.GetProperty("operationId").GetString())
            .ToHashSet();
        Assert.Contains("SubmitClaim", agentOps);
        Assert.Contains("GetClaim", agentOps);
        Assert.Contains("ListClaims", agentOps);
        Assert.Contains("EscalateClaim", agentOps);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "power-platform")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate power-platform directory.");
    }

    public void Dispose()
    {
        _factory.Dispose();
        if (File.Exists(_tempDbPath))
        {
            try { File.Delete(_tempDbPath); } catch { }
        }
    }
}
