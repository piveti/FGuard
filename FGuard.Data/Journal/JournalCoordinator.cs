using FGuard.Core.Contracts;

namespace FGuard.Data.Journal;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class JournalCoordinator(ClientJournal journal, ClientBinding binding,
    Func<RuleRequest, Task<RuleResultCode>> exchange)
{
    private static bool Terminal(RuleResultCode code) => code is RuleResultCode.Persisted or
        RuleResultCode.Conflict or RuleResultCode.Rejected or RuleResultCode.NotFound or RuleResultCode.InvalidRequest
        or RuleResultCode.UnsupportedVersion;

    public async Task<RuleResultCode> SendAsync(RuleRequest request, bool allowed)
    {
        if (!allowed) return RuleResultCode.Unauthorized;
        request = request with { ServiceInstanceId = binding.ServiceInstanceId };
        var entry = journal.Prepare(binding, request);
        return entry.State == JournalState.Unknown ? await RetryAsync(entry, true) : await SendPreparedAsync(entry);
    }

    private async Task<RuleResultCode> SendPreparedAsync(JournalEntry entry)
    {
        if (entry.State == JournalState.Confirmed) return entry.Result!.Value;
        var request = ClientJournal.Decode(entry);
        // Persist uncertainty before any bytes can leave the client.
        var marked = journal.Transition(binding, entry.RequestId, JournalState.Unknown);
        if (marked.State == JournalState.Confirmed) return marked.Result!.Value;
        RuleResultCode code;
        try { code = await exchange(request); }
        catch (Exception) { return RuleResultCode.UnknownOutcome; }
        if (!Terminal(code)) return code == RuleResultCode.Unauthorized ? code : RuleResultCode.UnknownOutcome;
        try { journal.Transition(binding, entry.RequestId, JournalState.Confirmed, code); }
        catch (Exception) { return RuleResultCode.UnknownOutcome; }
        return code;
    }

    public IReadOnlyList<JournalEntry> Pending() =>
        journal.Entries(binding).Where(e => e.State != JournalState.Confirmed).ToArray();
    public IReadOnlyList<JournalEntry> Entries() => journal.Entries(binding);

    public async Task<JournalEntry> ResolveAsync(JournalEntry entry)
    {
        if (entry.Binding != binding) throw new UnauthorizedAccessException();
        // Revalidate the current Windows identity and the durable entry before lookup.
        entry = journal.Entries(binding).Single(e => e.RequestId == entry.RequestId);
        _ = ClientJournal.Decode(entry);
        if (entry.State != JournalState.Unknown) return entry;
        RuleResultCode code;
        try { code = await exchange(new GetRequestResult(RuleProtocol.Version, entry.RequestId)
            { ServiceInstanceId = binding.ServiceInstanceId }); }
        catch (Exception) { return entry; }
        return Terminal(code) ? journal.Transition(binding, entry.RequestId, JournalState.Confirmed, code) : entry;
    }

    // Explicit user action only, after capability and binding have been revalidated.
    public async Task<RuleResultCode> RetryAsync(JournalEntry entry, bool allowed)
    {
        if (!allowed || entry.Binding != binding) return RuleResultCode.Unauthorized;
        _ = ClientJournal.Decode(entry);
        var current = journal.Entries(binding).Single(e => e.RequestId == entry.RequestId);
        if (current.State == JournalState.Confirmed) return current.Result!.Value;
        if (current.State == JournalState.Unknown)
        {
            RuleResultCode lookup;
            try
            {
                lookup = await exchange(new GetRequestResult(RuleProtocol.Version, entry.RequestId)
                    { ServiceInstanceId = binding.ServiceInstanceId });
            }
            catch (Exception) { return RuleResultCode.UnknownOutcome; }
            if (Terminal(lookup))
            {
                journal.Transition(binding, entry.RequestId, JournalState.Confirmed, lookup);
                return lookup;
            }
            if (lookup != RuleResultCode.UnknownOutcome) return lookup;
        }
        // A bound, authenticated service must provide transactional idempotency.
        return await SendPreparedAsync(current);
    }
}
