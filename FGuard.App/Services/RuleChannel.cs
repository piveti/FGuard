using FGuard.Core.Contracts;
using FGuard.Data.Transport;

namespace FGuard.App.Services;

public interface IRuleChannel
{
    Task<PipeReply> SendAsync(RuleRequest request, CancellationToken token);
}

internal sealed class RuleChannel : IRuleChannel
{
    public string? ExpectedServerSid { get; } = Environment.GetEnvironmentVariable("FGUARD_PIPE_SERVER_SID");
    public async Task<PipeReply> SendAsync(RuleRequest request, CancellationToken token)
    {
        string? sid = ExpectedServerSid;
        if (string.IsNullOrWhiteSpace(sid)) return new(request.RequestId, PipeStatus.Unavailable);
        try
        {
            return await new RulePipeClient("FGuard.Rules.v1", sid).SendAsync(request, TimeSpan.FromSeconds(5), token);
        }
        catch (ArgumentException) { return new(request.RequestId, PipeStatus.Unavailable); }
    }
}
