using FGuard.Core.Models;

namespace FGuard.Core.Contracts;

public static class RuleProtocol
{
    public const int Version = 1;
}

// Immutable form values. No persisted object or client-supplied owner.
public sealed record RuleDraft(string AppName, string ExecutablePath, TimeOnly StartTime,
    TimeOnly EndTime, System.Collections.Immutable.ImmutableArray<DayOfWeek> Days,
    string Message, bool Enabled)
{
    public static RuleDraft FromRule(BlockRule rule) => new(rule.AppName, rule.ExecutablePath,
        rule.StartTime, rule.EndTime, [.. rule.Days], rule.Message, rule.Enabled);
}

public abstract record RuleRequest(int ProtocolVersion, Guid RequestId)
{
    public Guid? ServiceInstanceId { get; init; }
}
public sealed record CreateRuleRequest(int ProtocolVersion, Guid RequestId, Guid RuleId, RuleDraft Draft)
    : RuleRequest(ProtocolVersion, RequestId);
public sealed record EditRuleRequest(int ProtocolVersion, Guid RequestId, Guid RuleId, long ExpectedRevision, RuleDraft Draft)
    : RuleRequest(ProtocolVersion, RequestId);
public sealed record DeleteRuleRequest(int ProtocolVersion, Guid RequestId, Guid RuleId, long ExpectedRevision)
    : RuleRequest(ProtocolVersion, RequestId);
public sealed record SetRuleEnabledRequest(int ProtocolVersion, Guid RequestId, Guid RuleId, long ExpectedRevision, bool Enabled)
    : RuleRequest(ProtocolVersion, RequestId);
public sealed record GetRequestResult(int ProtocolVersion, Guid RequestId)
    : RuleRequest(ProtocolVersion, RequestId);
public sealed record GetRuleObservation(int ProtocolVersion, Guid RequestId, Guid RuleId)
    : RuleRequest(ProtocolVersion, RequestId);
public sealed record ListRulesRequest(int ProtocolVersion, Guid RequestId, int Offset = 0, int Limit = 20,
    string Search = "", bool? Enabled = null)
    : RuleRequest(ProtocolVersion, RequestId);

public sealed record RuleListItem(Guid Id, long Revision, RuleDraft Draft, RuleObservation? Observation);
public sealed record RulePage(IReadOnlyList<RuleListItem> Items, int? NextOffset,
    RuleOperatingMode Mode, EmergencyState Emergency, bool MutationsAllowed, string MutationReason,
    Guid? ServiceInstanceId = null);

public enum RuleResultCode
{
    Persisted = 1, Rejected = 2, Conflict = 3, UnknownOutcome = 4,
    NotFound = 5, Unauthorized = 6, InvalidRequest = 7, UnsupportedVersion = 8, Observed = 9
}

// Persisted confirms storage only. UnknownOutcome includes client timeout after dispatch.
public sealed record RuleResult(Guid RequestId, RuleResultCode Code, Guid? RuleId = null, long? Revision = null,
    RuleObservation? Observation = null, RulePage? Page = null);

public static class RuleRequestValidation
{
    public static RuleResultCode? Validate(RuleRequest request)
    {
        if (request.ProtocolVersion != RuleProtocol.Version) return RuleResultCode.UnsupportedVersion;
        if (request.RequestId == Guid.Empty || request.ServiceInstanceId == Guid.Empty) return RuleResultCode.InvalidRequest;
        bool valid = request switch
        {
            CreateRuleRequest c => c.RuleId != Guid.Empty && ValidDraft(c.Draft),
            EditRuleRequest e => e.RuleId != Guid.Empty && e.ExpectedRevision > 0 && ValidDraft(e.Draft),
            DeleteRuleRequest d => d.RuleId != Guid.Empty && d.ExpectedRevision > 0,
            SetRuleEnabledRequest e => e.RuleId != Guid.Empty && e.ExpectedRevision > 0,
            GetRequestResult => true,
            GetRuleObservation o => o.RuleId != Guid.Empty,
            ListRulesRequest l => l.Offset is >= 0 and <= 1000000 && l.Limit is >= 1 and <= 20
                && l.Search is not null && l.Search.Length <= 200,
            _ => false
        };
        return valid ? null : RuleResultCode.InvalidRequest;
    }

    private static bool ValidDraft(RuleDraft? draft) => draft is not null
        && !string.IsNullOrWhiteSpace(draft.AppName) && draft.AppName.Length <= 200
        && !string.IsNullOrWhiteSpace(draft.ExecutablePath) && draft.ExecutablePath.Length <= 32767
        && draft.Message is not null && draft.Message.Length <= 2000
        && !draft.Days.IsDefaultOrEmpty && draft.Days.All(day => Enum.IsDefined(day))
        && draft.Days.Distinct().Count() == draft.Days.Length && draft.StartTime != draft.EndTime;
}

public enum EditorState { Draft, Dirty, Saving, Saved, Conflict, Failed, UnknownOutcome }
public enum ScheduleState { Unknown, Disabled, OutsideWindow, InWindow }
public enum PolicyObservationState { Unknown, Pending, Verified, RemovalPending, RemovalVerified, Failed, Diverged, Stale, Synchronizing }
public enum RuleOperatingMode { Unknown, Simulation, Audit, Block }
public enum EmergencyState { Unknown, Clear, Set }
public sealed record RuleObservation(Guid RuleId, long Revision, RuleOperatingMode Mode, string Window,
    bool DesiredBlock, DateTimeOffset ObservedAt, PolicyObservationState State, string Evidence);

// Future evidence must match revision, mode and evaluated schedule window and be fresh.
public sealed record PolicyEvidence(long Revision, RuleOperatingMode Mode, string ScheduleWindow,
    DateTimeOffset ObservedAt, PolicyObservationState State);

public static class RuleLifecycle
{
    public static EditorState AfterResult(RuleResultCode code) => code switch
    {
        RuleResultCode.Persisted => EditorState.Saved,
        RuleResultCode.Conflict => EditorState.Conflict,
        RuleResultCode.UnknownOutcome => EditorState.UnknownOutcome,
        _ => EditorState.Failed
    };

    public static PolicyObservationState EvaluateEvidence(PolicyEvidence? evidence, long revision,
        RuleOperatingMode mode, string window, DateTimeOffset now, TimeSpan maxAge)
    {
        if (evidence is null || mode == RuleOperatingMode.Unknown) return PolicyObservationState.Unknown;
        if (evidence.State == PolicyObservationState.Verified && mode != RuleOperatingMode.Block)
            return PolicyObservationState.Unknown;
        if (evidence.Revision != revision || evidence.Mode != mode || evidence.ScheduleWindow != window
            || evidence.ObservedAt > now || now - evidence.ObservedAt > maxAge)
            return PolicyObservationState.Stale;
        return evidence.State;
    }
}

// The host supplies this provider from authenticated server context, never request data.
public interface IRequestIdentityProvider
{
    string? GetAuthenticatedSid();
}

public interface IRuleAuthorizationPolicy
{
    bool Allows(string requesterSid, RuleRequest request, string? verifiedOwnerSid);
}

public sealed class RuleAuthorization(IRequestIdentityProvider identity, IRuleAuthorizationPolicy? policy = null)
{
    public bool IsAllowed(RuleRequest request, string? verifiedOwnerSid)
    {
        string? sid = identity.GetAuthenticatedSid();
        if (string.IsNullOrWhiteSpace(sid) || policy is null) return false;
        // Existing rule operations require ownership resolved by the server.
        if (request is EditRuleRequest or DeleteRuleRequest or SetRuleEnabledRequest
            && string.IsNullOrWhiteSpace(verifiedOwnerSid)) return false;
        return policy.Allows(sid, request, verifiedOwnerSid);
    }
}
