using System.IO.Pipes;
using System.Security.Principal;
using FGuard.Core.Contracts;
using FGuard.Data.Repositories;
using FGuard.Data.Rules;
using FGuard.Data.Reconciliation;
using FGuard.Data.Transport;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class PipeTests
{
    private sealed class Identity(string sid) : IRequestIdentityProvider
    {
        public string GetAuthenticatedSid() => sid;
    }
    private sealed class Policy : IRuleAuthorizationPolicy
    {
        public bool Allows(string sid, RuleRequest request, string? owner) =>
            request is CreateRuleRequest && owner is null || sid == owner;
    }

    public static void Run(Action<bool, string> check)
    {
        RunAsync(check).GetAwaiter().GetResult();
    }

    private static async Task RunAsync(Action<bool, string> check)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User!.Value;
        string name = "FGuard.Test." + Guid.NewGuid().ToString("N");
        string dir = Path.Combine(Path.GetTempPath(), "FGuard-pipe-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        using var stop = new CancellationTokenSource();
        Task? running = null;
        try
        {
            _ = new RuleRepository(dir);
            string path = Path.Combine(dir, "fguard.db");
            new RuleCommandStore(path, new Identity(sid)).Migrate();
            new ReconcileStore(path).Migrate();
            string? observed = null;
            var server = new RulePipeServer(name, sid, sid, (actor, request) =>
            {
                observed = actor;
                if (request is ListRulesRequest list)
                    return new ReconcileStore(path).List(list, new Identity(actor), new Policy(), _ => null, false);
                return new RuleCommandStore(path, new Identity(actor), new Policy(), _ => { }).Execute(request);
            }, testMutations: true);
            running = server.RunAsync(stop.Token);
            var client = new RulePipeClient(name, sid);
            var draft = new RuleDraft("Teste", @"C:\Apps\test.exe", new(8,0), new(18,0), [DayOfWeek.Monday], "", true);
            var request = new CreateRuleRequest(1, Guid.NewGuid(), Guid.NewGuid(), draft);
            var first = await client.SendAsync(request, TimeSpan.FromSeconds(5));
            check(first.Status == PipeStatus.Result && first.Result?.Code == RuleResultCode.Persisted && observed == sid,
                "Pipe real identifica cliente por impersonação");
            var replay = await client.SendAsync(request, TimeSpan.FromSeconds(5));
            var lookup = await client.SendAsync(new GetRequestResult(1, request.RequestId), TimeSpan.FromSeconds(5));
            check(replay.Result == first.Result && lookup.Result == first.Result, "Replay e consulta após reconexão");
            var list = await client.SendAsync(new ListRulesRequest(1, Guid.NewGuid(), Search: "Teste"), TimeSpan.FromSeconds(5));
            check(list.Result?.Page is { MutationsAllowed: false } page && page.Items.Single().Id == request.RuleId,
                "Listagem tipada atravessa pipe");
            var divergent = await client.SendAsync(request with { Draft = draft with { AppName = "Outra" } }, TimeSpan.FromSeconds(5));
            check(divergent.Result?.Code == RuleResultCode.Rejected, "Replay divergente rejeitado");
            var badServer = await new RulePipeClient(name, "S-1-5-18").SendAsync(request, TimeSpan.FromSeconds(5));
            check(badServer.Status == PipeStatus.Unavailable, "Servidor com identidade incorreta rejeitado");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            check((await client.SendAsync(request, TimeSpan.FromSeconds(1), cancelled.Token)).Status == PipeStatus.Cancelled,
                "Cancelamento antes do envio");
            var absent = new RulePipeClient(name + ".absent", sid);
            check((await absent.SendAsync(request, TimeSpan.FromMilliseconds(200))).Status == PipeStatus.Unavailable,
                "Timeout de conexão limitado");
            using (var raw = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await raw.ConnectAsync(timeout.Token);
                await PipeProtocol.Write(raw, "{\"Version\":9,\"Operation\":\"result\",\"Body\":{}}"u8.ToArray(), timeout.Token);
                var reply = System.Text.Json.JsonSerializer.Deserialize<PipeReply>(await PipeProtocol.Read(raw, timeout.Token));
                check(reply?.Status == PipeStatus.Incompatible, "Versão incompatível rejeitada no pipe");
            }
            using (var raw = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await raw.ConnectAsync(timeout.Token);
                await PipeProtocol.Write(raw, "invalid"u8.ToArray(), timeout.Token);
                var reply = System.Text.Json.JsonSerializer.Deserialize<PipeReply>(await PipeProtocol.Read(raw, timeout.Token));
                check(reply?.Status == PipeStatus.InvalidMessage, "Mensagem inválida rejeitada no pipe");
            }
            using (var raw = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await raw.ConnectAsync(timeout.Token);
                await raw.WriteAsync(new byte[] { 0, 1, 0, 1 }, timeout.Token);
                bool closed = false;
                try { closed = await raw.ReadAsync(new byte[1], timeout.Token) == 0; }
                catch (IOException) { closed = true; }
                check(closed, "Frame excessivo encerra conexão");
            }
        }
        finally
        {
            stop.Cancel();
            if (running is not null)
                try { await running; } catch (OperationCanceledException) { }
            string full = Path.GetFullPath(dir);
            if (Path.GetDirectoryName(full) == Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
                && Path.GetFileName(full).StartsWith("FGuard-pipe-test-")) Directory.Delete(full, true);
        }
    }
}
