using System.Text.Json;

namespace FGuard.Core.Contracts;

// Keeps an interrupted attempt available even if the form is edited or closed.
public sealed class RuleSubmissionTracker
{
    private readonly Dictionary<string, RuleRequest> pending = new();
    public IReadOnlyList<RuleRequest> Pending => pending.Values.ToArray();

    public async Task<RuleResultCode> SendAsync(bool allowed, RuleRequest template,
        Func<RuleRequest, Task<RuleResultCode>> send)
    {
        if (!allowed) return RuleResultCode.Unauthorized;
        var request = Prepare(template);
        RuleResultCode code;
        try { code = await send(request); }
        catch (Exception) { code = RuleResultCode.UnknownOutcome; }
        Complete(request.RequestId, code);
        return code;
    }

    public RuleRequest Prepare(RuleRequest template)
    {
        RuleRequest Normalize(RuleRequest r) => r switch
        {
            CreateRuleRequest c => c with { RequestId = Guid.Empty, Draft = Sort(c.Draft) },
            EditRuleRequest e => e with { RequestId = Guid.Empty, Draft = Sort(e.Draft) },
            DeleteRuleRequest d => d with { RequestId = Guid.Empty },
            SetRuleEnabledRequest s => s with { RequestId = Guid.Empty },
            _ => throw new ArgumentException("Comando mutável esperado.")
        };
        static RuleDraft Sort(RuleDraft d) => d with { Days = [.. d.Days.OrderBy(x => (int)x)] };
        var normalized = Normalize(template);
        string key = JsonSerializer.Serialize(normalized, normalized.GetType());
        if (pending.TryGetValue(key, out var existing)) return existing;
        RuleRequest request = normalized switch
        {
            CreateRuleRequest c => c with { RequestId = Guid.NewGuid() },
            EditRuleRequest e => e with { RequestId = Guid.NewGuid() },
            DeleteRuleRequest d => d with { RequestId = Guid.NewGuid() },
            SetRuleEnabledRequest s => s with { RequestId = Guid.NewGuid() },
            _ => throw new InvalidOperationException()
        };
        pending.Add(key, request);
        return request;
    }

    public void Complete(Guid requestId, RuleResultCode code)
    {
        if (code is RuleResultCode.UnknownOutcome or RuleResultCode.Unauthorized) return;
        foreach (var key in pending.Where(p => p.Value.RequestId == requestId).Select(p => p.Key).ToArray())
            pending.Remove(key);
    }
}
