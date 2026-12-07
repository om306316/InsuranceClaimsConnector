using Microsoft.Data.Sqlite;
using ClaimsConnector.Api.Models;

namespace ClaimsConnector.Api.Data;

public sealed class ClaimsRepository
{
    private readonly string _connectionString;

    public ClaimsRepository(string connectionString)
    {
        _connectionString = connectionString;
        InitializeSchema();
    }

    private void InitializeSchema()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS claims (
                claim_id TEXT PRIMARY KEY,
                idempotency_key TEXT UNIQUE,
                policy_number TEXT NOT NULL,
                claimant_name TEXT NOT NULL,
                incident_type TEXT NOT NULL,
                claim_amount REAL NOT NULL,
                description TEXT NOT NULL,
                triage_route TEXT NOT NULL,
                status TEXT NOT NULL,
                risk_score INTEGER NOT NULL,
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS claim_audit_events (
                event_id INTEGER PRIMARY KEY AUTOINCREMENT,
                claim_id TEXT NOT NULL,
                action TEXT NOT NULL,
                actor TEXT NOT NULL,
                details TEXT NOT NULL,
                created_at_utc TEXT NOT NULL,
                FOREIGN KEY (claim_id) REFERENCES claims(claim_id)
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public ClaimRecord? FindByIdempotencyKey(string idempotencyKey)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT claim_id FROM claims WHERE idempotency_key = $key LIMIT 1;";
        cmd.Parameters.AddWithValue("$key", idempotencyKey);
        var claimId = cmd.ExecuteScalar() as string;
        return claimId is null ? null : GetById(claimId);
    }

    public void InsertClaim(ClaimRecord claim, string actor, string auditDetails)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO claims (
                    claim_id, idempotency_key, policy_number, claimant_name, incident_type,
                    claim_amount, description, triage_route, status, risk_score,
                    created_at_utc, updated_at_utc
                ) VALUES (
                    $claim_id, $idempotency_key, $policy_number, $claimant_name, $incident_type,
                    $claim_amount, $description, $triage_route, $status, $risk_score,
                    $created_at_utc, $updated_at_utc
                );
                """;
            cmd.Parameters.AddWithValue("$claim_id", claim.ClaimId);
            cmd.Parameters.AddWithValue("$idempotency_key", (object?)claim.IdempotencyKey ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$policy_number", claim.PolicyNumber);
            cmd.Parameters.AddWithValue("$claimant_name", claim.ClaimantName);
            cmd.Parameters.AddWithValue("$incident_type", claim.IncidentType);
            cmd.Parameters.AddWithValue("$claim_amount", (double)claim.ClaimAmount);
            cmd.Parameters.AddWithValue("$description", claim.Description);
            cmd.Parameters.AddWithValue("$triage_route", claim.TriageRoute);
            cmd.Parameters.AddWithValue("$status", claim.Status);
            cmd.Parameters.AddWithValue("$risk_score", claim.RiskScore);
            cmd.Parameters.AddWithValue("$created_at_utc", claim.CreatedAtUtc);
            cmd.Parameters.AddWithValue("$updated_at_utc", claim.UpdatedAtUtc);
            cmd.ExecuteNonQuery();
        }

        InsertAuditEvent(conn, tx, claim.ClaimId, "SUBMITTED", actor, auditDetails, claim.CreatedAtUtc);
        tx.Commit();
    }

    public ClaimRecord? GetById(string claimId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT claim_id, idempotency_key, policy_number, claimant_name, incident_type,
                   claim_amount, description, triage_route, status, risk_score,
                   created_at_utc, updated_at_utc
            FROM claims WHERE claim_id = $id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", claimId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;

        var record = ReadClaim(reader);
        var events = GetAuditEvents(conn, claimId);
        return record with { AuditEvents = events };
    }

    public IReadOnlyList<ClaimRecord> ListClaims(string? status = null)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        if (string.IsNullOrWhiteSpace(status))
        {
            cmd.CommandText = """
                SELECT claim_id, idempotency_key, policy_number, claimant_name, incident_type,
                       claim_amount, description, triage_route, status, risk_score,
                       created_at_utc, updated_at_utc
                FROM claims ORDER BY created_at_utc DESC LIMIT 100;
                """;
        }
        else
        {
            cmd.CommandText = """
                SELECT claim_id, idempotency_key, policy_number, claimant_name, incident_type,
                       claim_amount, description, triage_route, status, risk_score,
                       created_at_utc, updated_at_utc
                FROM claims WHERE status = $status ORDER BY created_at_utc DESC LIMIT 100;
                """;
            cmd.Parameters.AddWithValue("$status", status.Trim());
        }

        var results = new List<ClaimRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(ReadClaim(reader));
        }
        return results;
    }

    public ClaimRecord? EscalateClaim(string claimId, string reason, string escalatedBy)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();

        var now = DateTime.UtcNow.ToString("O");
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE claims
                SET status = 'Escalated', triage_route = 'SpecialInvestigations', updated_at_utc = $now
                WHERE claim_id = $id;
                """;
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", claimId);
            if (cmd.ExecuteNonQuery() == 0)
            {
                return null;
            }
        }

        InsertAuditEvent(conn, tx, claimId, "ESCALATED", escalatedBy, reason, now);
        tx.Commit();
        return GetById(claimId);
    }

    private static void InsertAuditEvent(
        SqliteConnection conn,
        SqliteTransaction tx,
        string claimId,
        string action,
        string actor,
        string details,
        string createdAtUtc)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO claim_audit_events (claim_id, action, actor, details, created_at_utc)
            VALUES ($claim_id, $action, $actor, $details, $created_at_utc);
            """;
        cmd.Parameters.AddWithValue("$claim_id", claimId);
        cmd.Parameters.AddWithValue("$action", action);
        cmd.Parameters.AddWithValue("$actor", actor);
        cmd.Parameters.AddWithValue("$details", details);
        cmd.Parameters.AddWithValue("$created_at_utc", createdAtUtc);
        cmd.ExecuteNonQuery();
    }

    private static IReadOnlyList<ClaimAuditEvent> GetAuditEvents(SqliteConnection conn, string claimId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT event_id, claim_id, action, actor, details, created_at_utc
            FROM claim_audit_events
            WHERE claim_id = $id
            ORDER BY event_id ASC;
            """;
        cmd.Parameters.AddWithValue("$id", claimId);
        var events = new List<ClaimAuditEvent>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            events.Add(new ClaimAuditEvent(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5)
            ));
        }
        return events;
    }

    private static ClaimRecord ReadClaim(SqliteDataReader r) => new(
        ClaimId: r.GetString(0),
        IdempotencyKey: r.IsDBNull(1) ? null : r.GetString(1),
        PolicyNumber: r.GetString(2),
        ClaimantName: r.GetString(3),
        IncidentType: r.GetString(4),
        ClaimAmount: Convert.ToDecimal(r.GetDouble(5)),
        Description: r.GetString(6),
        TriageRoute: r.GetString(7),
        Status: r.GetString(8),
        RiskScore: r.GetInt32(9),
        CreatedAtUtc: r.GetString(10),
        UpdatedAtUtc: r.GetString(11)
    );
}
