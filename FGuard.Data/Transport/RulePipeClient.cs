using System.ComponentModel;
using System.IO.Pipes;
using System.Text.Json;
using FGuard.Core.Contracts;

namespace FGuard.Data.Transport;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class RulePipeClient
{
    private readonly string name, serverSid;
    public RulePipeClient(string name, string expectedServerSid)
    {
        this.name = PipeSecurity.ValidateName(name);
        serverSid = PipeSecurity.ValidateSid(expectedServerSid);
    }

    public async Task<PipeReply> SendAsync(RuleRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        bool sent = false;
        try
        {
            using NamedPipeClientStream pipe = await ConnectAsync(deadline.Token);
            PipeSecurity.VerifyServer(pipe.SafePipeHandle, serverSid);
            byte[] bytes = PipeProtocol.Encode(request);
            sent = true;
            await PipeProtocol.Write(pipe, bytes, deadline.Token);
            var reply = JsonSerializer.Deserialize<PipeReply>(await PipeProtocol.Read(pipe, deadline.Token));
            if (reply is null || reply.RequestId != request.RequestId && reply.RequestId != Guid.Empty)
                return new(request.RequestId, PipeStatus.UnknownOutcome);
            try { await pipe.WriteAsync(new byte[] { 1 }, deadline.Token); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            return reply with { RequestId = request.RequestId };
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException
            or OperationCanceledException or JsonException or InvalidDataException)
        {
            return new(request.RequestId, sent ? PipeStatus.UnknownOutcome :
                cancellationToken.IsCancellationRequested ? PipeStatus.Cancelled : PipeStatus.Unavailable);
        }
    }

    private async Task<NamedPipeClientStream> ConnectAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            // Identification permits token inspection and prevents server impersonation of the client.
            var handle = PipeSecurity.CreateFile(@"\\.\pipe\" + name, PipeSecurity.ClientAccess, 0, IntPtr.Zero,
                3, 0x40110000, IntPtr.Zero);
            if (!handle.IsInvalid) return new NamedPipeClientStream(PipeDirection.InOut, true, true, handle);
            int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            handle.Dispose();
            if (error is not (2 or 231)) throw new Win32Exception(error);
            await Task.Delay(100, token);
        }
    }
}
