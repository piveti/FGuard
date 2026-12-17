using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using FGuard.Core.Contracts;
using FGuard.Data.Rules;

namespace FGuard.Data.Transport;

// One bounded connection at a time. First-instance creation detects a pre-existing pipe.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class RulePipeServer
{
    private readonly string name, serverSid, clientSid;
    private readonly Func<string, RuleRequest, RuleResult> dispatch;
    private readonly bool testMutations;

    public RulePipeServer(string name, string serverSid, string clientSid, Func<string, RuleRequest, RuleResult> dispatch)
        : this(name, serverSid, clientSid, dispatch, false) { }

    internal RulePipeServer(string name, string serverSid, string clientSid,
        Func<string, RuleRequest, RuleResult> dispatch, bool testMutations)
    {
        this.name = PipeSecurity.ValidateName(name);
        this.serverSid = PipeSecurity.ValidateSid(serverSid);
        this.clientSid = PipeSecurity.ValidateSid(clientSid);
        this.dispatch = dispatch;
        this.testMutations = testMutations;
    }

    public async Task RunAsync(CancellationToken stop)
    {
        using var self = WindowsIdentity.GetCurrent();
        if (self.User?.Value != serverSid) throw new UnauthorizedAccessException("Conta do servidor incompatível.");
        using var pipe = PipeSecurity.Create(name, serverSid, clientSid);
        while (!stop.IsCancellationRequested)
        {
            await pipe.WaitForConnectionAsync(stop);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var bytes = await PipeProtocol.Read(pipe, deadline.Token);
                string? actor = null;
                pipe.RunAsClient(() => actor = new ImpersonatedWindowsIdentityProvider().GetAuthenticatedSid());
                // Impersonation has ended before dispatch or any asynchronous continuation.
                PipeReply reply;
                try
                {
                    var request = PipeProtocol.Decode(bytes);
                    var invalid = RuleRequestValidation.Validate(request);
                    if (actor != clientSid || (!testMutations && request is not (GetRequestResult or GetRuleObservation or ListRulesRequest)))
                        reply = new(request.RequestId, PipeStatus.Unauthorized);
                    else if (invalid == RuleResultCode.UnsupportedVersion)
                        reply = new(request.RequestId, PipeStatus.Incompatible);
                    else if (invalid is not null)
                        reply = new(request.RequestId, PipeStatus.InvalidMessage);
                    else
                        reply = new(request.RequestId, PipeStatus.Result, dispatch(actor, request));
                }
                catch (NotSupportedException) { reply = new(Guid.Empty, PipeStatus.Incompatible); }
                catch (JsonException) { reply = new(Guid.Empty, PipeStatus.InvalidMessage); }
                await PipeProtocol.Write(pipe, JsonSerializer.SerializeToUtf8Bytes(reply), deadline.Token);
                // DisconnectNamedPipe may discard unread output. Bound the wait for receipt.
                using var ackDeadline = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                ackDeadline.CancelAfter(TimeSpan.FromSeconds(2));
                await pipe.ReadExactlyAsync(new byte[1], ackDeadline.Token);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Close this connection. A committed request can be queried after reconnecting.
            }
            finally
            {
                try { pipe.Disconnect(); }
                catch (IOException) { }
            }
        }
    }
}
