# Insurance Claims Power Platform Custom Connector

An independent C#/.NET 10 backend service and Power Platform integration package for automated insurance claim intake, SQL-backed deterministic triage, retry-safe Power Automate orchestration, and governed Copilot Studio agent actions.

## Architecture

```mermaid
flowchart LR
    PA["Power Automate Cloud Flow"] -->|"OpenAPI 2.0 + X-API-Key + Idempotency-Key"| API["ClaimsConnector.Api (.NET 10 / C#)"]
    CS["Copilot Studio Agent"] -->|"Custom Connector Actions"| API
    API --> SVC["ClaimTriageService"]
    SVC --> DB[("SQLite SQL Store: claims + claim_audit_events")]
```

## What Is Included
- **`src/ClaimsConnector.Api/`**: C#/.NET 10 Minimal API with constant-time `X-API-Key` authentication, `Idempotency-Key` replay safety, deterministic risk triage (`AutoApprove`, `AdjusterReview`, `SpecialInvestigations`), and parameterized SQL persistence + audit trail.
- **`power-platform/connector/`**: OpenAPI 2.0 `apiDefinition.swagger.json` and `apiProperties.json` ready for Power Platform Custom Connector import (`paconn create`).
- **`power-platform/flows/claim-intake-triage-flow.json`**: Power Automate Cloud Flow definition invoking `SubmitClaim` with `Idempotency-Key` and branching by `triageRoute`.
- **`power-platform/copilot-studio/claims-triage-agent-manifest.json`**: Copilot Studio agent action manifest with human-in-the-loop confirmation on `EscalateClaim`.
- **`tests/ClaimsConnector.Tests/`**: Automated xUnit integration & contract tests validating auth, triage rules, idempotency, SQL audit persistence, escalation, and alignment between the API and Power Platform specs.
- **`.github/workflows/ci.yml`**: GitHub Actions CI pipeline running `dotnet restore`, `dotnet build`, and `dotnet test`.

## Local Setup & Verification

```bash
dotnet restore
dotnet build
dotnet test
```

Run the API locally:
```bash
dotnet run --project src/ClaimsConnector.Api
```

Sample request:
```bash
curl -X POST http://localhost:5000/api/v1/claims \
  -H "Content-Type: application/json" \
  -H "X-API-Key: dev-local-connector-key" \
  -H "Idempotency-Key: demo-run-001" \
  -d '{"policyNumber":"POL-100234","claimantName":"Aarav Sharma","incidentType":"GlassRepair","claimAmount":450,"description":"Windshield chip repair"}'
```
