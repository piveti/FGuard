using System.Globalization;
using System.Text.Json;
using FGuard.Core.Contracts;
using FGuard.Core.Models;
using FGuard.Data.Rules;

namespace FGuard.Data.Reconciliation;

public sealed record RuleHead(Guid Id, long Revision, bool Deleted, BlockRule Rule);
public sealed record ReconcileSnapshot(IReadOnlyList<RuleHead> Rules, RuleOperatingMode Mode, bool Emergency);
public sealed record ObservationRecord(RuleObservation Observation, int Attempts, DateTimeOffset RetryAfter, bool Permanent);

public sealed class ReconcileStore(string path)
{
    private SqliteConnection Open(bool readOnly = false) => new(path, readOnly, create: false);
    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    // Explicit migration only. Never called by the Worker.
    public void Migrate()
    {
        if (!RuleCommandStore.HasSupportedSchema(path)) throw new InvalidOperationException("Schema 2.2 necessário.");
        using var db = Open();
        db.Query("BEGIN IMMEDIATE");
        try
        {
            db.Query("CREATE TABLE IF NOT EXISTS reconcile_schema (version INTEGER NOT NULL)");
            var version = db.Query("SELECT version FROM reconcile_schema").SingleOrDefault();
            if (version is not null)
            {
                if (version[0] != "1") throw new InvalidOperationException("Schema incompatível.");
            }
            else
            {
                db.Query("CREATE TABLE reconcile_observations (id TEXT PRIMARY KEY, record TEXT NOT NULL)");
                db.Query("CREATE TABLE reconcile_attempts (id INTEGER PRIMARY KEY AUTOINCREMENT, rule_id TEXT NOT NULL, record TEXT NOT NULL)");
                db.Query("CREATE TABLE reconcile_claim (slot INTEGER PRIMARY KEY CHECK(slot=1), token TEXT NOT NULL, acquired TEXT NOT NULL)");
                db.Query("INSERT INTO reconcile_schema VALUES(1)");
            }
            db.Query("COMMIT");
        }
        catch { try { db.Query("ROLLBACK"); } catch (InvalidOperationException) { } throw; }
    }

    // Call only while holding PolicyGate. An abandoned claim is recovered by the next
    // exclusive gate holder. No SQLite transaction spans a Windows call.
    public Guid Claim()
    {
        var token = Guid.NewGuid();
        using var db = Open();
        db.Query("INSERT INTO reconcile_claim VALUES(1,?1,?2) ON CONFLICT(slot) DO UPDATE SET token=excluded.token,acquired=excluded.acquired",
            token.ToString("D"), DateTimeOffset.UtcNow.ToString("O"));
        return token;
    }

    public void Release(Guid token)
    {
        using var db = Open();
        db.Query("DELETE FROM reconcile_claim WHERE slot=1 AND token=?1", token.ToString("D"));
    }

    public ReconcileSnapshot Snapshot(Guid? only = null)
    {
        using var db = Open(true);
        db.Query("BEGIN");
        try
        {
            if (db.Query("SELECT version FROM reconcile_schema").SingleOrDefault()?[0] != "1")
                throw new InvalidOperationException("Schema de reconciliação incompatível.");
            var rows = only is { } id
                ? db.Query("SELECT id,revision,deleted,json FROM rule_heads WHERE id=?1 ORDER BY id", id.ToString("D"))
                : db.Query("SELECT id,revision,deleted,json FROM rule_heads ORDER BY id");
            var heads = rows
                .Select(r => new RuleHead(Guid.Parse(r[0]), long.Parse(r[1], CultureInfo.InvariantCulture),
                    r[2] == "1", JsonSerializer.Deserialize<BlockRule>(r[3])!)).ToArray();
            string? State(string key) => db.Query("SELECT value FROM state WHERE key=?1", key).FirstOrDefault()?[0];
            var mode = State("mode")?.ToLowerInvariant() switch
            {
                "simulation" => RuleOperatingMode.Simulation, "audit" => RuleOperatingMode.Audit,
                "block" => RuleOperatingMode.Block, _ => RuleOperatingMode.Unknown
            };
            bool emergency = State("emergency") == "true";
            db.Query("COMMIT");
            return new(heads, mode, emergency);
        }
        catch { try { db.Query("ROLLBACK"); } catch (InvalidOperationException) { } throw; }
    }

    public ObservationRecord? Read(Guid id)
    {
        using var db = Open(true);
        var row = db.Query("SELECT record FROM reconcile_observations WHERE id=?1", id.ToString("D")).FirstOrDefault();
        return row is null ? null : JsonSerializer.Deserialize<ObservationRecord>(row[0]);
    }

    public RuleResult Query(GetRuleObservation request, IRequestIdentityProvider identity,
        IRuleAuthorizationPolicy policy, Func<Guid, RuleObservation?> current)
    {
        if (RuleRequestValidation.Validate(request) is { } invalid) return new(request.RequestId, invalid);
        using var db = Open(true);
        var owner = db.Query("SELECT owner FROM rule_heads WHERE id=?1", request.RuleId.ToString("D"))
            .FirstOrDefault()?[0];
        if (owner is null || !new RuleAuthorization(identity, policy).IsAllowed(request, owner))
            return new(request.RequestId, RuleResultCode.Unauthorized);
        var observation = current(request.RuleId);
        return observation is null ? new(request.RequestId, RuleResultCode.UnknownOutcome)
            : new(request.RequestId, RuleResultCode.Observed, request.RuleId, observation.Revision, observation);
    }

    public RuleResult List(ListRulesRequest request, IRequestIdentityProvider identity,
        IRuleAuthorizationPolicy policy, Func<Guid, RuleObservation?> current, bool emergencyLatch)
    {
        if (RuleRequestValidation.Validate(request) is { } invalid) return new(request.RequestId, invalid);
        string? actor = identity.GetAuthenticatedSid();
        if (string.IsNullOrWhiteSpace(actor) || !new RuleAuthorization(identity, policy).IsAllowed(request, actor))
            return new(request.RequestId, RuleResultCode.Unauthorized);
        using var db = Open(true);
        var rows = db.Query("""
            SELECT id,revision,json FROM rule_heads WHERE owner=?1 AND deleted=0
            AND (?4='' OR instr(lower(json_extract(json,'$.AppName')),lower(?4))>0
                OR instr(lower(json_extract(json,'$.ExecutablePath')),lower(?4))>0)
            AND (?5='' OR json_extract(json,'$.Enabled')=CAST(?5 AS INTEGER))
            ORDER BY id LIMIT ?2 OFFSET ?3
            """, actor, (request.Limit + 1).ToString(CultureInfo.InvariantCulture),
            request.Offset.ToString(CultureInfo.InvariantCulture), request.Search,
            request.Enabled is null ? "" : request.Enabled.Value ? "1" : "0");
        string? State(string key) => db.Query("SELECT value FROM state WHERE key=?1", key).FirstOrDefault()?[0];
        var mode = State("mode")?.ToLowerInvariant() switch
        {
            "simulation" => RuleOperatingMode.Simulation, "audit" => RuleOperatingMode.Audit,
            "block" => RuleOperatingMode.Block, _ => RuleOperatingMode.Unknown
        };
        var emergency = emergencyLatch ? EmergencyState.Set : State("emergency") switch
        {
            "true" => EmergencyState.Set, "false" => EmergencyState.Clear, _ => EmergencyState.Unknown
        };
        var items = rows.Take(request.Limit).Select(r => new RuleListItem(Guid.Parse(r[0]),
            long.Parse(r[1], CultureInfo.InvariantCulture), RuleDraft.FromRule(JsonSerializer.Deserialize<BlockRule>(r[2])!),
            current(Guid.Parse(r[0])))).ToList();
        int? next = rows.Count > request.Limit ? checked(request.Offset + items.Count) : null;
        RuleResult Result() => new(request.RequestId, RuleResultCode.Observed,
            Page: new(items.ToArray(), next, mode, emergency, false, "Mutações de produção desativadas."));
        // Keep framed replies below the transport limit, including envelope overhead.
        while (JsonSerializer.SerializeToUtf8Bytes(Result()).Length > 60000 && items.Count > 1)
        {
            items.RemoveAt(items.Count - 1);
            next = checked(request.Offset + items.Count);
        }
        return JsonSerializer.SerializeToUtf8Bytes(Result()).Length > 60000
            ? new(request.RequestId, RuleResultCode.Rejected) : Result();
    }

    public void Record(ObservationRecord record)
    {
        using var db = Open();
        db.Query("BEGIN IMMEDIATE");
        try
        {
            var o = record.Observation;
            string json = JsonSerializer.Serialize(record);
            var previousRow = db.Query("SELECT record FROM reconcile_observations WHERE id=?1", o.RuleId.ToString("D")).FirstOrDefault();
            var previous = previousRow is null ? null : JsonSerializer.Deserialize<ObservationRecord>(previousRow[0]);
            db.Query("INSERT INTO reconcile_observations VALUES(?1,?2) ON CONFLICT(id) DO UPDATE SET record=excluded.record",
                o.RuleId.ToString("D"), json);
            if (previous is null || previous.Attempts != record.Attempts || previous.Permanent != record.Permanent ||
                previous.Observation with { ObservedAt = o.ObservedAt } != o)
                db.Query("INSERT INTO reconcile_attempts(rule_id,record) VALUES(?1,?2)", o.RuleId.ToString("D"), json);
            db.Query("COMMIT");
        }
        catch { try { db.Query("ROLLBACK"); } catch (InvalidOperationException) { } throw; }
    }

    // Outbox entries remain immutable. A newer head supersedes older work only after
    // observing the current desired state. The head includes deletion tombstones.
    public IReadOnlyList<PendingRuleWork> Outbox() => new RuleCommandStore(path,
        new NoIdentity()).ReadPending();

    private sealed class NoIdentity : IRequestIdentityProvider { public string? GetAuthenticatedSid() => null; }
}
