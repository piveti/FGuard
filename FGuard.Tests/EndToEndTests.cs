using System.Security.Principal;
using System.Security.Cryptography;
using System.ComponentModel;
using FGuard.Core.Contracts;
using FGuard.Core.Models;
using FGuard.Data.Journal;
using FGuard.Data.Repositories;
using FGuard.Data.Rules;
using FGuard.Data.Reconciliation;
using FGuard.Data.Transport;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class EndToEndTests
{
    private sealed class Identity(string sid) : IRequestIdentityProvider
    {
        public string GetAuthenticatedSid() => sid;
    }
    private sealed class TestAuthorization : IRuleAuthorizationPolicy
    {
        public bool Allows(string sid, RuleRequest request, string? owner) =>
            request is CreateRuleRequest && owner is null || sid == owner;
    }
    private sealed class Policy : IReconciliationPolicy
    {
        public List<ManagedPolicyRule> Owned = [];
        public readonly string External = "external";
        public Action? AfterApply;
        public Task<PolicyView> ReadAsync(CancellationToken token) => Task.FromResult(new PolicyView(true, Owned.ToArray()));
        public Task ApplyAsync(IReadOnlyList<BlockRule> desired, CancellationToken token)
        {
            Owned = desired.Select(r => new ManagedPolicyRule(Guid.Parse(r.Id), r.UserSid, r.ExecutablePath)).ToList();
            AfterApply?.Invoke();
            return Task.CompletedTask;
        }
    }
    private sealed class Release(SemaphoreSlim gate) : IDisposable { public void Dispose() => gate.Release(); }

    public static void Run(Action<bool, string> check) => RunAsync(check).GetAwaiter().GetResult();
    private static async Task RunAsync(Action<bool, string> check)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User!.Value;
        string root = Path.Combine(Path.GetTempPath(), "FGuard-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string name = "FGuard.Test." + Guid.NewGuid().ToString("N");
        // The production binding uses the fixed name. The fixture uses a unique pipe.
        var binding = new ClientBinding(sid, sid, Guid.NewGuid(), "FGuard.Rules.v1");
        CancellationTokenSource stop = new();
        Task? running = null;
        try
        {
            var repo = new RuleRepository(root);
            string path = Path.Combine(root, "fguard.db");
            var commands = new RuleCommandStore(path, new Identity(sid), new TestAuthorization(), _ => { });
            commands.Migrate();
            var observations = new ReconcileStore(path);
            observations.Migrate();
            ReconciliationEngine? engine = null;
            bool loseReply = true;
            void Start()
            {
                var server = new RulePipeServer(name, sid, sid, (actor, request) =>
                {
                    if (request.ServiceInstanceId != binding.ServiceInstanceId)
                        return new(request.RequestId, RuleResultCode.Unauthorized);
                    if (request is GetRuleObservation observation)
                        return observations.Query(observation, new Identity(actor), new TestAuthorization(), id => engine?.Current(id));
                    if (request is ListRulesRequest list)
                        return observations.List(list, new Identity(actor), new TestAuthorization(), id => engine?.Current(id), false);
                    var result = new RuleCommandStore(path, new Identity(actor), new TestAuthorization(), _ => { }).Execute(request);
                    if (loseReply && request is CreateRuleRequest)
                    { loseReply = false; throw new IOException("Resposta perdida após COMMIT."); }
                    return result;
                }, testMutations: true);
                running = server.RunAsync(stop.Token);
            }
            async Task Stop()
            {
                stop.Cancel();
                if (running is not null)
                    try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
            Start();
            var client = new RulePipeClient(name, sid);
            async Task<RuleResultCode> Exchange(RuleRequest request)
            {
                var reply = await client.SendAsync(request, TimeSpan.FromSeconds(5));
                if (reply.Status != PipeStatus.Result || reply.Result is null) throw new IOException("Canal indisponível.");
                return reply.Result.Code;
            }
            string journalPath = Path.Combine(root, "journal");
            byte[] key = RandomNumberGenerator.GetBytes(32);
            byte[] TestProtection(byte[] data, bool encrypt)
            {
                using var cipher = new AesGcm(key, 16);
                if (encrypt)
                {
                    byte[] nonce = RandomNumberGenerator.GetBytes(12), tag = new byte[16], output = new byte[data.Length];
                    cipher.Encrypt(nonce, data, output, tag);
                    return [.. nonce, .. tag, .. output];
                }
                byte[] plain = new byte[data.Length - 28];
                cipher.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain);
                return plain;
            }
            JournalCoordinator Coordinator() => new(new ClientJournal(journalPath, TestProtection), binding, Exchange);
            var draft = new RuleDraft("Teste", @"C:\Apps\test.exe", new(0,0), new(23,59,59),
                [.. Enum.GetValues<DayOfWeek>()], "", true);
            var create = new CreateRuleRequest(1, Guid.NewGuid(), Guid.NewGuid(), draft);
            var code = await Coordinator().SendAsync(create, true);
            var pending = Coordinator().Pending().Single();
            check(code == RuleResultCode.UnknownOutcome && pending.State == JournalState.Unknown,
                "Resposta perdida após COMMIT preserva diário");
            var resolved = await Coordinator().ResolveAsync(pending);
            check(resolved.Result == RuleResultCode.Persisted && Coordinator().Pending().Count == 0,
                "Reabertura consulta resultado autenticado");
            await Stop();
            stop.Dispose(); stop = new(); Start();
            var bound = create with { ServiceInstanceId = binding.ServiceInstanceId };
            check(await Exchange(bound) == RuleResultCode.Persisted && commands.ReadPending().Count == 1,
                "Reinício e replay preservam efeito único");
            check(await Exchange(new EditRuleRequest(1, Guid.NewGuid(), create.RuleId, 1, draft with { AppName = "Editada" })
                { ServiceInstanceId = binding.ServiceInstanceId }) == RuleResultCode.Persisted, "Edição integrada");
            check(await Exchange(new EditRuleRequest(1, Guid.NewGuid(), create.RuleId, 1, draft)
                { ServiceInstanceId = binding.ServiceInstanceId }) == RuleResultCode.Conflict, "Conflito integrado");
            repo.SetState("mode", "Block");
            var policy = new Policy();
            using var mutex = new SemaphoreSlim(1);
            bool emergency = false;
            async Task<IDisposable> Gate(CancellationToken ct) { await mutex.WaitAsync(ct); return new Release(mutex); }
            engine = new ReconciliationEngine(observations, policy, Gate, () => emergency, true);
            using var interrupted = new CancellationTokenSource();
            policy.AfterApply = () => { interrupted.Cancel(); throw new OperationCanceledException(interrupted.Token); };
            try { await engine.RunOnceAsync(interrupted.Token); } catch (OperationCanceledException) { }
            policy.AfterApply = null;
            await engine.RunOnceAsync(CancellationToken.None);
            check(engine.Current(create.RuleId)?.State == PolicyObservationState.Verified && policy.External == "external",
                "Outbox e observação retomam após aplicação simulada");
            var observed = await client.SendAsync(new GetRuleObservation(1, Guid.NewGuid(), create.RuleId)
                { ServiceInstanceId = binding.ServiceInstanceId }, TimeSpan.FromSeconds(5));
            check(observed.Result?.Observation?.State == PolicyObservationState.Verified,
                "Observação retorna pelo pipe autorizado");
            var listed = await client.SendAsync(new ListRulesRequest(1, Guid.NewGuid())
                { ServiceInstanceId = binding.ServiceInstanceId }, TimeSpan.FromSeconds(5));
            check(listed.Result?.Page?.Items.Single().Observation?.State == PolicyObservationState.Verified,
                "Listagem retorna evidência reconciliada");
            var observation = await client.SendAsync(new GetRequestResult(1, create.RequestId)
                { ServiceInstanceId = binding.ServiceInstanceId }, TimeSpan.FromSeconds(5));
            check(observation.Result?.Code == RuleResultCode.Persisted, "Consulta após reinício");
            check(await Exchange(new SetRuleEnabledRequest(1, Guid.NewGuid(), create.RuleId, 2, false)
                { ServiceInstanceId = binding.ServiceInstanceId }) == RuleResultCode.Persisted, "Desabilitação integrada");
            emergency = true;
            await engine.RunOnceAsync(CancellationToken.None);
            check(policy.Owned.Count == 1, "Emergência impede aplicação normal");
            emergency = false;
            await engine.RunOnceAsync(CancellationToken.None);
            check(engine.Current(create.RuleId)?.State == PolicyObservationState.RemovalVerified, "Remoção simulada observada");
            check(await Exchange(new DeleteRuleRequest(1, Guid.NewGuid(), create.RuleId, 3)
                { ServiceInstanceId = binding.ServiceInstanceId }) == RuleResultCode.Persisted, "Exclusão integrada");
            repo.SetState("mode", "Simulation");
            await engine.RunOnceAsync(CancellationToken.None);
            check(engine.Current(create.RuleId)?.State == PolicyObservationState.RemovalVerified, "Modo reavaliado");
            check(await Exchange(new GetRequestResult(1, create.RequestId) { ServiceInstanceId = Guid.NewGuid() })
                == RuleResultCode.Unauthorized, "Outro ambiente recusado");
            var foreign = new JournalCoordinator(new ClientJournal(journalPath, TestProtection), binding with { ServiceInstanceId = Guid.NewGuid() }, Exchange);
            check(foreign.Pending().Count == 0, "Diário não mistura ambientes");
            int sends = 0;
            bool offline = false;
            Guid attempted = Guid.Empty;
            Task<RuleResultCode> RetryExchange(RuleRequest request)
            {
                if (offline) throw new IOException("Indisponível.");
                if (request is GetRequestResult) return Task.FromResult(RuleResultCode.UnknownOutcome);
                sends++;
                if (attempted == Guid.Empty) attempted = request.RequestId;
                else check(attempted == request.RequestId, "Reenvio usa identificador original");
                return Task.FromResult(sends == 1 ? RuleResultCode.UnknownOutcome : RuleResultCode.Persisted);
            }
            var retry = new JournalCoordinator(new ClientJournal(journalPath, TestProtection), binding, RetryExchange);
            await retry.SendAsync(new CreateRuleRequest(1, Guid.NewGuid(), Guid.NewGuid(), draft), true);
            var uncertain = retry.Pending().Single();
            offline = true;
            check(await retry.RetryAsync(uncertain, true) == RuleResultCode.UnknownOutcome && sends == 1,
                "Consulta indisponível impede reenvio");
            offline = false;
            check(await retry.RetryAsync(uncertain, true) == RuleResultCode.Persisted && sends == 2,
                "Reenvio explícito após consulta usa idempotência");
            bool journalSent = false, journalFailed = false;
            try
            {
                await new JournalCoordinator(new ClientJournal(Path.Combine(root, "fault"), (_, _) => throw new IOException("falha")),
                    binding, _ => { journalSent = true; return Task.FromResult(RuleResultCode.Persisted); })
                    .SendAsync(new CreateRuleRequest(1, Guid.NewGuid(), Guid.NewGuid(), draft), true);
            }
            catch (IOException) { journalFailed = true; }
            check(journalFailed && !journalSent, "Falha de gravação impede envio");
            var other = new CreateRuleRequest(1, Guid.NewGuid(), Guid.NewGuid(), draft);
            new RuleCommandStore(path, new Identity("outro"), new TestAuthorization(), _ => { }).Execute(other);
            var denied = await client.SendAsync(new GetRuleObservation(1, Guid.NewGuid(), other.RuleId)
                { ServiceInstanceId = binding.ServiceInstanceId }, TimeSpan.FromSeconds(5));
            check(denied.Result?.Code == RuleResultCode.Unauthorized, "Consulta de proprietário diferente negada");
            try
            {
                var protectedBytes = UserProtection.Transform([1, 2, 3], true);
                check(UserProtection.Transform(protectedBytes, false).SequenceEqual(new byte[] { 1, 2, 3 }), "DPAPI usuário");
            }
            catch (Win32Exception ex)
            {
                Console.WriteLine($"SKIP DPAPI indisponível neste perfil Windows ({ex.NativeErrorCode}).");
                bool failedClosed = false, sentProtected = false;
                try
                {
                    await new JournalCoordinator(new ClientJournal(Path.Combine(root, "native")), binding,
                        _ => { sentProtected = true; return Task.FromResult(RuleResultCode.Persisted); })
                        .SendAsync(create with { RequestId = Guid.NewGuid() }, true);
                }
                catch (Win32Exception) { failedClosed = true; }
                check(failedClosed && !sentProtected, "Falha DPAPI impede envio");
            }
            bool sent = false;
            var blocked = new JournalCoordinator(new ClientJournal(Path.Combine(root, "missing", "journal")), binding,
                _ => { sent = true; return Task.FromResult(RuleResultCode.Persisted); });
            check(await blocked.SendAsync(create, false) == RuleResultCode.Unauthorized && !sent, "Bloqueio impede envio");
        }
        finally
        {
            stop.Cancel();
            if (running is not null)
                try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            stop.Dispose();
            string full = Path.GetFullPath(root);
            if (Path.GetDirectoryName(full) == Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
                && Path.GetFileName(full).StartsWith("FGuard-e2e-")) Directory.Delete(full, true);
        }
    }
}
