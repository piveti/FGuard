using System.Globalization;
using System.Text.Json;
using FGuard.Core.Contracts;
using FGuard.Core.Models;
using FGuard.Core.Services;

namespace FGuard.Data.Rules;

public sealed record PendingRuleWork(Guid RuleId, long Revision, string? PreviousJson, string CurrentJson, bool Deleted);

// Explicit migration and command execution only. No Windows policy operations.
public sealed class RuleCommandStore
{
    private readonly string path;
    private readonly IRequestIdentityProvider identity;
    private readonly IRuleAuthorizationPolicy? policy;
    private readonly Action<RuleDraft> validateTarget;
    private readonly Action<string>? checkpoint;

    public RuleCommandStore(string databasePath, IRequestIdentityProvider identity,
        IRuleAuthorizationPolicy? policy = null, Action<RuleDraft>? validateTarget = null)
        : this(databasePath, identity, policy, validateTarget, null) { }

    internal RuleCommandStore(string databasePath, IRequestIdentityProvider identity,
        IRuleAuthorizationPolicy? policy, Action<RuleDraft>? validateTarget, Action<string>? checkpoint)
    {
        path = databasePath;
        this.identity = identity;
        this.policy = policy;
        this.validateTarget = validateTarget ?? (draft =>
            TargetValidator.Validate(draft.ExecutablePath, Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                AppContext.BaseDirectory));
        this.checkpoint = checkpoint;
    }

    private SqliteConnection Open() => new(path, create: false);
    public static bool HasSupportedSchema(string databasePath)
    {
        using var db = new SqliteConnection(databasePath, readOnly: true, create: false);
        return db.Query("SELECT version FROM fg_schema").SingleOrDefault()?[0] == "1";
    }
    private static string Number(long n) => n.ToString(CultureInfo.InvariantCulture);
    private static void Rollback(SqliteConnection db)
    {
        try { db.Query("ROLLBACK"); } catch (InvalidOperationException) { }
    }

    public void Migrate()
    {
        using var db = Open();
        db.Query("BEGIN IMMEDIATE");
        try
        {
            db.Query("CREATE TABLE IF NOT EXISTS fg_schema (version INTEGER NOT NULL)");
            var version = db.Query("SELECT version FROM fg_schema").FirstOrDefault();
            if (version is not null)
            {
                if (version[0] != "1") throw new InvalidOperationException("Versão de schema incompatível.");
                db.Query("COMMIT");
                return;
            }
            db.Query("CREATE TABLE rule_heads (id TEXT PRIMARY KEY, owner TEXT NOT NULL, revision INTEGER NOT NULL, deleted INTEGER NOT NULL, json TEXT NOT NULL)");
            db.Query("CREATE TABLE rule_versions (id TEXT NOT NULL, revision INTEGER NOT NULL, actor TEXT NOT NULL, at TEXT NOT NULL, deleted INTEGER NOT NULL, json TEXT NOT NULL, PRIMARY KEY(id,revision))");
            db.Query("CREATE TABLE rule_requests (actor TEXT NOT NULL, request_id TEXT NOT NULL, fingerprint TEXT NOT NULL, result TEXT NOT NULL, PRIMARY KEY(actor,request_id))");
            db.Query("CREATE TABLE rule_outbox (id TEXT NOT NULL, revision INTEGER NOT NULL, previous_json TEXT, current_json TEXT NOT NULL, deleted INTEGER NOT NULL, PRIMARY KEY(id,revision))");
            foreach (var row in db.Query("SELECT id,json FROM rules"))
            {
                var rule = JsonSerializer.Deserialize<BlockRule>(row[1]) ?? throw new InvalidOperationException("Regra legada inválida.");
                if (!Guid.TryParse(row[0], out var id) || id == Guid.Empty || rule.Id != row[0] || string.IsNullOrWhiteSpace(rule.UserSid))
                    throw new InvalidOperationException("Identidade de regra legada inválida.");
                string key = id.ToString("D");
                db.Query("INSERT INTO rule_heads VALUES(?1,?2,1,0,?3)", key, rule.UserSid, row[1]);
                db.Query("INSERT INTO rule_versions VALUES(?1,1,?2,?3,0,?4)", key, "migration", DateTimeOffset.UtcNow.ToString("O"), row[1]);
                // Legacy policies may exist. Preserve a reconciliation record for the imported snapshot.
                db.Query("INSERT INTO rule_outbox VALUES(?1,1,NULL,?2,0)", key, row[1]);
            }
            db.Query("INSERT INTO fg_schema VALUES(1)");
            db.Query("COMMIT");
        }
        catch { Rollback(db); throw; }
    }

    private sealed class CapturedIdentity(string sid) : IRequestIdentityProvider
    {
        public string GetAuthenticatedSid() => sid;
    }

    public RuleResult Execute(RuleRequest request)
    {
        var invalid = RuleRequestValidation.Validate(request);
        if (invalid is not null) return new(request.RequestId, invalid.Value);
        string? actor = identity.GetAuthenticatedSid();
        if (string.IsNullOrWhiteSpace(actor) || policy is null) return new(request.RequestId, RuleResultCode.Unauthorized);
        var authorization = new RuleAuthorization(new CapturedIdentity(actor), policy);
        if (request is GetRequestResult) return Lookup(request, actor, authorization);

        Guid id = request switch
        {
            CreateRuleRequest c => c.RuleId, EditRuleRequest e => e.RuleId,
            DeleteRuleRequest d => d.RuleId, SetRuleEnabledRequest e => e.RuleId,
            _ => throw new ArgumentException("Comando desconhecido.")
        };
        string key = id.ToString("D");
        string fingerprint = CommandFingerprint.Compute(request);
        using var db = Open();
        db.Query("BEGIN IMMEDIATE");
        try
        {
            var head = db.Query("SELECT owner,revision,deleted,json FROM rule_heads WHERE id=?1", key).FirstOrDefault();
            string? owner = head?[0];
            if (!authorization.IsAllowed(request, owner))
            {
                db.Query("ROLLBACK");
                return new(request.RequestId, RuleResultCode.Unauthorized);
            }
            var prior = db.Query("SELECT fingerprint,result FROM rule_requests WHERE actor=?1 AND request_id=?2",
                actor, request.RequestId.ToString("D")).FirstOrDefault();
            if (prior is not null)
            {
                db.Query("ROLLBACK");
                return prior[0] == fingerprint ? JsonSerializer.Deserialize<RuleResult>(prior[1])!
                    : new(request.RequestId, RuleResultCode.Rejected);
            }

            long revision = head is null ? 0 : long.Parse(head[1], CultureInfo.InvariantCulture);
            long expected = request switch
            {
                EditRuleRequest e => e.ExpectedRevision, DeleteRuleRequest d => d.ExpectedRevision,
                SetRuleEnabledRequest e => e.ExpectedRevision, _ => 0
            };
            RuleResult result;
            if (request is CreateRuleRequest && head is not null)
                result = new(request.RequestId, RuleResultCode.Conflict, id, revision);
            else if (request is not CreateRuleRequest && (head is null || head[2] == "1"))
                result = new(request.RequestId, RuleResultCode.NotFound, id);
            else if (expected != revision)
                result = new(request.RequestId, RuleResultCode.Conflict, id, revision);
            else
            {
                RuleDraft? draft = request switch { CreateRuleRequest c => c.Draft, EditRuleRequest e => e.Draft, _ => null };
                if (draft is not null) validateTarget(draft);
                var rule = head is null ? new BlockRule { Id = key, UserSid = actor }
                    : JsonSerializer.Deserialize<BlockRule>(head[3])!;
                string? previous = head?[3];
                if (draft is not null)
                {
                    rule.AppName = draft.AppName; rule.ExecutablePath = draft.ExecutablePath;
                    rule.StartTime = draft.StartTime; rule.EndTime = draft.EndTime;
                    rule.Days = [.. draft.Days]; rule.Message = draft.Message; rule.Enabled = draft.Enabled;
                }
                if (request is SetRuleEnabledRequest enabled) rule.Enabled = enabled.Enabled;
                bool deleted = request is DeleteRuleRequest;
                revision = checked(revision + 1);
                string json = JsonSerializer.Serialize(rule);
                string rev = Number(revision);
                string del = deleted ? "1" : "0";
                db.Query("INSERT INTO rule_heads VALUES(?1,?2,?3,?4,?5) ON CONFLICT(id) DO UPDATE SET revision=excluded.revision,deleted=excluded.deleted,json=excluded.json",
                    key, rule.UserSid, rev, del, json);
                // Maintain the existing Worker read model until its consumer is upgraded.
                if (deleted) db.Query("DELETE FROM rules WHERE id=?1", rule.Id);
                else db.Query("INSERT INTO rules(id,json) VALUES(?1,?2) ON CONFLICT(id) DO UPDATE SET json=excluded.json", rule.Id, json);
                db.Query("INSERT INTO rule_versions VALUES(?1,?2,?3,?4,?5,?6)", key, rev, actor, DateTimeOffset.UtcNow.ToString("O"), del, json);
                db.Query("INSERT INTO history(at,message) VALUES(?1,?2)", DateTimeOffset.UtcNow.ToString("O"), $"[Regra] {key} revisão {rev} por {actor}");
                checkpoint?.Invoke("history");
                db.Query("INSERT INTO rule_outbox VALUES(?1,?2,?3,?4,?5)", key, rev, previous ?? "", json, del);
                result = new(request.RequestId, RuleResultCode.Persisted, id, revision);
            }
            db.Query("INSERT INTO rule_requests VALUES(?1,?2,?3,?4)", actor, request.RequestId.ToString("D"), fingerprint, JsonSerializer.Serialize(result));
            checkpoint?.Invoke("result");
            db.Query("COMMIT");
            return result;
        }
        catch { Rollback(db); throw; }
    }

    private RuleResult Lookup(RuleRequest request, string actor, RuleAuthorization authorization)
    {
        if (!authorization.IsAllowed(request, actor)) return new(request.RequestId, RuleResultCode.Unauthorized);
        using var db = new SqliteConnection(path, readOnly: true, create: false);
        var row = db.Query("SELECT result FROM rule_requests WHERE actor=?1 AND request_id=?2", actor, request.RequestId.ToString("D")).FirstOrDefault();
        return row is null ? new(request.RequestId, RuleResultCode.UnknownOutcome) : JsonSerializer.Deserialize<RuleResult>(row[0])!;
    }

    internal IReadOnlyList<PendingRuleWork> ReadPending()
    {
        using var db = new SqliteConnection(path, readOnly: true, create: false);
        return db.Query("SELECT id,revision,previous_json,current_json,deleted FROM rule_outbox ORDER BY id,revision")
            .Select(r => new PendingRuleWork(Guid.Parse(r[0]), long.Parse(r[1], CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(r[2]) ? null : r[2], r[3], r[4] == "1")).ToArray();
    }
}
