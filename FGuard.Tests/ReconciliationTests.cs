using System.Collections.Immutable;
using FGuard.Core.Contracts;
using FGuard.Core.Models;
using FGuard.Data.Reconciliation;
using FGuard.Data.Repositories;
using FGuard.Data.Rules;

internal static class ReconciliationTests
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
    private sealed class FakePolicy : IReconciliationPolicy
    {
        public List<ManagedPolicyRule> Owned = [];
        public readonly string External = "external";
        public int Applies, Reads;
        public Exception? Failure;
        public Action? OnRead, AfterApply;
        public Task<PolicyView> ReadAsync(CancellationToken token)
        {
            Reads++;
            if (Failure is { } ex) throw ex;
            OnRead?.Invoke();
            return Task.FromResult(new PolicyView(true, Owned.ToArray()));
        }
        public Task ApplyAsync(IReadOnlyList<BlockRule> desired, CancellationToken token)
        {
            Applies++;
            Owned = desired.Select(r => new ManagedPolicyRule(Guid.Parse(r.Id), r.UserSid, r.ExecutablePath)).ToList();
            AfterApply?.Invoke();
            return Task.CompletedTask;
        }
    }
    private sealed class Release(SemaphoreSlim semaphore) : IDisposable
    {
        public void Dispose() => semaphore.Release();
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "FGuard-reconcile-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            var repo = new RuleRepository(dir);
            string path = Path.Combine(dir, "fguard.db");
            var commands = new RuleCommandStore(path, new Identity("alice"), new Policy(), _ => { });
            commands.Migrate();
            var store = new ReconcileStore(path);
            store.Migrate();
            store.Migrate();
            var draft = new RuleDraft("Teste", @"C:\Apps\test.exe", new(0, 0), new(23, 59, 59),
                Enum.GetValues<DayOfWeek>().ToImmutableArray(), "", true);
            var create = new CreateRuleRequest(1, Guid.NewGuid(), Guid.NewGuid(), draft);
            check(commands.Execute(create).Code == RuleResultCode.Persisted, "Preparação da reconciliação");
            repo.SetState("mode", "Block");
            var fake = new FakePolicy();
            using var mutex = new SemaphoreSlim(1);
            async Task<IDisposable> Gate(CancellationToken ct) { await mutex.WaitAsync(ct); return new Release(mutex); }
            bool emergency = false;
            ReconciliationEngine Engine() => new(new ReconcileStore(path), fake, Gate, () => emergency, true);
            void Run() => Engine().RunOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            PolicyObservationState State() => Engine().Current(create.RuleId)!.State;
            var list = new ListRulesRequest(1, Guid.NewGuid(), Search: "teste", Enabled: true);
            check(store.List(list, new Identity("alice"), new Policy(), Engine().Current, false).Page?.Items.Count == 1,
                "Listagem autorizada pesquisa nome e habilitação");
            check(store.List(list, new Identity("bob"), new Policy(), Engine().Current, false).Page?.Items.Count == 0
                && store.List(list with { Enabled = false }, new Identity("alice"), new Policy(), Engine().Current, false).Page?.Items.Count == 0,
                "Listagem respeita proprietário e filtro");
            check(store.List(list, new Identity("alice"), new Policy(), Engine().Current, false).Page?.MutationsAllowed == false,
                "Capacidade de produção bloqueada");

            // Simulate an abandoned durable claim, then reopen and reclaim under the gate.
            var abandoned = store.Claim();
            var readOnly = new ReconciliationEngine(store, fake, Gate, () => emergency, false);
            readOnly.RunOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            check(fake.Applies == 0 && readOnly.Current(create.RuleId)!.State == PolicyObservationState.Diverged,
                "Aplicação de produção desativada não modifica política");
            using (var interrupted = new CancellationTokenSource())
            {
                fake.OnRead = () => { interrupted.Cancel(); throw new OperationCanceledException(interrupted.Token); };
                try { Engine().RunOnceAsync(interrupted.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { }
                fake.OnRead = null;
            }
            check(fake.Applies == 0, "Interrupção anterior à aplicação não altera política");
            Run();
            check(State() == PolicyObservationState.Verified && fake.Applies == 1 && store.Outbox().Count == 1,
                "Reabertura recupera trabalho e verifica configuração");
            store.Release(abandoned);
            Run();
            check(fake.Applies == 1 && fake.External == "external", "Consulta evita reaplicação e preserva política externa");
            var query = new GetRuleObservation(1, Guid.NewGuid(), create.RuleId);
            check(store.Query(query, new Identity("bob"), new Policy(), Engine().Current).Code == RuleResultCode.Unauthorized
                && store.Query(query, new Identity("alice"), new Policy(), Engine().Current).Code == RuleResultCode.Observed,
                "Observação isolada por identidade");
            bool legacyDenied = false;
            try { repo.Save(new BlockRule()); } catch (InvalidOperationException) { legacyDenied = true; }
            check(legacyDenied, "Escritor legado bloqueado");

            repo.SetState("mode", "Simulation");
            check(State() == PolicyObservationState.Stale, "Mudança de modo invalida evidência");
            Run();
            check(State() == PolicyObservationState.RemovalPending && fake.Applies == 1,
                "Simulação não afirma bloqueio nem modifica política");
            repo.SetState("mode", "Block");
            var disable = new SetRuleEnabledRequest(1, Guid.NewGuid(), create.RuleId, 1, false);
            commands.Execute(disable);
            Run();
            check(State() == PolicyObservationState.RemovalVerified && fake.Owned.Count == 0,
                "Desabilitação confirma ausência por consulta");
            commands.Execute(new DeleteRuleRequest(1, Guid.NewGuid(), create.RuleId, 2));
            Run();
            check(State() == PolicyObservationState.RemovalVerified && store.Outbox().Any(w => w.RuleId == create.RuleId && w.Deleted),
                "Exclusão mantém tombstone e evidência");

            var second = create with { RequestId = Guid.NewGuid(), RuleId = Guid.NewGuid() };
            commands.Execute(second);
            emergency = true;
            int before = fake.Applies;
            Run();
            check(fake.Applies == before, "Emergência impede aplicação normal");
            emergency = false;
            fake.Failure = new IOException("indisponível");
            Run();
            check(Engine().Current(second.RuleId)!.State == PolicyObservationState.Failed,
                "Consulta indisponível não confirma ausência");
            int reads = fake.Reads;
            Run();
            check(fake.Reads == reads, "Falha transitória respeita espera");
            fake.Failure = new PolicyFailure("negado", true);
            // Change revision to invalidate the previous retry context.
            commands.Execute(new EditRuleRequest(1, Guid.NewGuid(), second.RuleId, 1, draft with { AppName = "Novo" }));
            Run();
            reads = fake.Reads;
            Run();
            check(fake.Reads == reads && store.Read(second.RuleId)!.Permanent, "Falha permanente não repete");
            fake.Failure = null;
            commands.Execute(new EditRuleRequest(1, Guid.NewGuid(), second.RuleId, 2, draft));
            fake.OnRead = () =>
            {
                fake.OnRead = null;
                commands.Execute(new EditRuleRequest(1, Guid.NewGuid(), second.RuleId, 3, draft with { AppName = "Concorrente" }));
            };
            Run();
            check(fake.Applies == before && Engine().Current(second.RuleId)!.State == PolicyObservationState.Stale,
                "Revisão alterada impede aplicação antiga");
            // Interrupt after external application, before recording verification.
            using var cancelled = new CancellationTokenSource();
            fake.AfterApply = () => { cancelled.Cancel(); throw new OperationCanceledException(cancelled.Token); };
            try { Engine().RunOnceAsync(cancelled.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
            fake.AfterApply = null;
            before = fake.Applies;
            Run();
            check(fake.Applies == before && Engine().Current(second.RuleId)!.State == PolicyObservationState.Verified,
                "Retomada consulta antes de repetir aplicação");
            Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Engine().RunOnceAsync(CancellationToken.None))).GetAwaiter().GetResult();
            check(fake.Applies == before, "Processamento serializado sem efeito duplicado");
            repo.SetState("mode", "Audit");
            check(Engine().Current(second.RuleId)!.State == PolicyObservationState.Stale, "Auditoria invalida bloqueio anterior");
            repo.SetState("mode", "Block");
            commands.Execute(new EditRuleRequest(1, Guid.NewGuid(), second.RuleId, 4,
                draft with { StartTime = new(13, 0), EndTime = new(14, 0) }));
            var time = new DateTimeOffset(DateTime.Today.AddHours(12));
            var scheduled = new ReconciliationEngine(store, fake, Gate, () => emergency, true, () => time);
            scheduled.RunOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            check(scheduled.Current(second.RuleId)!.State == PolicyObservationState.RemovalVerified,
                "Fora da agenda remove configuração gerenciada");
            time = time.AddMinutes(90);
            check(scheduled.Current(second.RuleId)!.State == PolicyObservationState.Stale, "Virada de agenda invalida observação");
            scheduled.RunOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            check(scheduled.Current(second.RuleId)!.State == PolicyObservationState.Verified,
                "Agenda reavaliada sem novo comando");
            mutex.Wait();
            var waiting = scheduled.RunOnceAsync(CancellationToken.None);
            check(!waiting.IsCompleted, "Trava compartilhada impede processamento concorrente");
            emergency = true;
            before = fake.Applies;
            mutex.Release();
            waiting.GetAwaiter().GetResult();
            check(fake.Applies == before, "Emergência reavaliada após liberação da trava");
            emergency = false;
            fake.Owned.Add(new(Guid.NewGuid(), "alice", @"C:\Apps\orphan.exe"));
            scheduled.RunOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
            check(fake.Applies == before && store.Read(second.RuleId)!.Permanent,
                "Política sem registro impede remoção automática");
        }
        finally
        {
            string full = Path.GetFullPath(dir);
            if (Path.GetDirectoryName(full) == Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
                && Path.GetFileName(full).StartsWith("FGuard-reconcile-test-")) Directory.Delete(full, true);
        }
    }
}
