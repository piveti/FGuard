using System.Text.Json;
using FGuard.Core.Contracts;
using FGuard.Core.Models;
using FGuard.Core.Services;

namespace FGuard.Data.Reconciliation;

public sealed record ManagedPolicyRule(Guid Id, string Sid, string Path);
public sealed record PolicyView(bool ExeEnabled, IReadOnlyList<ManagedPolicyRule> Owned);
public interface IReconciliationPolicy
{
    Task<PolicyView> ReadAsync(CancellationToken token);
    Task ApplyAsync(IReadOnlyList<BlockRule> desired, CancellationToken token);
}
public sealed class PolicyFailure(string message, bool permanent) : Exception(message)
{
    public bool Permanent { get; } = permanent;
}

public sealed class ReconciliationEngine(ReconcileStore store, IReconciliationPolicy policy,
    Func<CancellationToken, Task<IDisposable>> acquireGate, Func<bool> emergencyLatch, bool allowApply,
    Func<DateTimeOffset>? clock = null)
{
    private DateTimeOffset Now() => clock?.Invoke() ?? DateTimeOffset.Now;
    public static string Window(RuleHead head, DateTimeOffset now)
    {
        var local = now.LocalDateTime;
        return $"{local:yyyy-MM-dd}|{TimeZoneInfo.Local.GetUtcOffset(local)}|{RuleEvaluator.IsActive(head.Rule, local)}";
    }

    private static bool Same(ReconcileSnapshot a, ReconcileSnapshot b) =>
        a.Mode == b.Mode && a.Emergency == b.Emergency && a.Rules.Count == b.Rules.Count &&
        a.Rules.Zip(b.Rules).All(pair => pair.First.Id == pair.Second.Id &&
            pair.First.Revision == pair.Second.Revision && pair.First.Deleted == pair.Second.Deleted);

    private static bool Matches(PolicyView view, IReadOnlyList<BlockRule> desired) =>
        (desired.Count == 0 || view.ExeEnabled) && view.Owned.Count == desired.Count &&
        desired.All(r => Guid.TryParse(r.Id, out var id) && view.Owned.Count(o => o.Id == id &&
            string.Equals(o.Sid, r.UserSid, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(o.Path, r.ExecutablePath, StringComparison.OrdinalIgnoreCase)) == 1);

    public async Task RunOnceAsync(CancellationToken token)
    {
        using var gate = await acquireGate(token);
        var claim = store.Claim();
        try { await RunClaimedAsync(token); }
        finally { store.Release(claim); }
    }

    private async Task RunClaimedAsync(CancellationToken token)
    {
        var snapshot = store.Snapshot();
        if (snapshot.Emergency || emergencyLatch()) return;
        // Each head must have durable work, including deletion tombstones.
        var work = store.Outbox();
        if (snapshot.Rules.Any(h => !work.Any(w => w.RuleId == h.Id && w.Revision == h.Revision)))
            throw new InvalidOperationException("Outbox incompleta.");
        var now = Now();
        var desired = snapshot.Mode == RuleOperatingMode.Block
            ? snapshot.Rules.Where(h => !h.Deleted && RuleEvaluator.IsActive(h.Rule, now.LocalDateTime)).Select(h => h.Rule).ToArray()
            : Array.Empty<BlockRule>();
        if (snapshot.Mode == RuleOperatingMode.Unknown) return;

        RuleObservation Observation(RuleHead h, PolicyObservationState state, string evidence) =>
            new(h.Id, h.Revision, snapshot.Mode, Window(h, now),
                desired.Any(r => r.Id == h.Rule.Id), now, state, evidence);
        bool ContextMatches(ObservationRecord old, RuleHead h) => old.Observation.Revision == h.Revision &&
            old.Observation.Mode == snapshot.Mode && old.Observation.Window == Window(h, now);
        var old = snapshot.Rules.Select(h => store.Read(h.Id)).ToArray();
        if (old.Length > 0 && old.Select((r, i) => r is not null &&
            r.RetryAfter > now && ContextMatches(r, snapshot.Rules[i])).All(x => x)) return;

        // The gate is the exclusive claim. A crash releases it; Synchronizing is retried by reading Windows first.
        for (int i = 0; i < snapshot.Rules.Count; i++)
            if (old[i] is null || !ContextMatches(old[i]!, snapshot.Rules[i]))
                store.Record(new(Observation(snapshot.Rules[i], PolicyObservationState.Pending, "Aguardando consulta."), 0, now, false));
        try
        {
            var view = await policy.ReadAsync(token);
            // Never remove an owned rule whose identity has no durable local head.
            if (view.Owned.Any(r => !snapshot.Rules.Any(h => h.Id == r.Id)))
                throw new PolicyFailure("Política gerenciada sem registro correspondente.", true);
            if (!Matches(view, desired) && allowApply && snapshot.Mode != RuleOperatingMode.Simulation)
            {
                var latest = store.Snapshot();
                var currentTime = Now();
                if (!Same(snapshot, latest) || emergencyLatch() ||
                    snapshot.Rules.Any(h => Window(h, now) != Window(h, currentTime)))
                {
                    foreach (var h in snapshot.Rules)
                        store.Record(new(Observation(h, PolicyObservationState.Stale, "Contexto alterado."), 0, now, false));
                    return;
                }
                foreach (var h in snapshot.Rules)
                    store.Record(new(Observation(h, PolicyObservationState.Synchronizing, "Aplicação iniciada."), 0, now, false));
                await policy.ApplyAsync(desired, token);
                view = await policy.ReadAsync(token);
            }
            var after = store.Snapshot();
            bool stale = !Same(snapshot, after) || emergencyLatch() ||
                snapshot.Rules.Any(h => Window(h, now) != Window(h, Now()));
            bool matches = Matches(view, desired);
            foreach (var h in snapshot.Rules)
            {
                bool wantsBlock = desired.Any(r => r.Id == h.Rule.Id);
                bool present = view.Owned.Any(r => r.Id == h.Id);
                var state = stale ? PolicyObservationState.Stale
                    : wantsBlock ? (matches ? PolicyObservationState.Verified : PolicyObservationState.Diverged)
                    : !present ? PolicyObservationState.RemovalVerified : PolicyObservationState.RemovalPending;
                store.Record(new(Observation(h, state, "Configuração local observada; eficácia de execução não verificada."), 0, now, false));
            }
        }
        catch (Exception ex) when (ex is IOException or PolicyFailure or InvalidOperationException ||
            ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            bool permanent = ex is PolicyFailure { Permanent: true };
            for (int i = 0; i < snapshot.Rules.Count; i++)
            {
                var h = snapshot.Rules[i];
                int attempts = old[i] is { } previous && ContextMatches(previous, h) ? previous.Attempts + 1 : 1;
                var delay = TimeSpan.FromSeconds(permanent ? 300 : Math.Min(300, 5 * Math.Pow(2, Math.Min(attempts - 1, 6))));
                store.Record(new(Observation(h, PolicyObservationState.Failed, "Consulta ou aplicação indisponível."),
                    attempts, permanent ? DateTimeOffset.MaxValue : now + delay, permanent));
            }
        }
    }

    public RuleObservation? Current(Guid id)
    {
        var snapshot = store.Snapshot(id);
        var head = snapshot.Rules.SingleOrDefault();
        var record = store.Read(id)?.Observation;
        if (head is null || record is null) return null;
        var now = Now();
        if (snapshot.Emergency || emergencyLatch() || record.ObservedAt > now || record.Revision != head.Revision ||
            record.Mode != snapshot.Mode || record.Window != Window(head, now) ||
            now - record.ObservedAt > TimeSpan.FromMinutes(2))
            return record with { State = PolicyObservationState.Stale };
        return record;
    }
}
