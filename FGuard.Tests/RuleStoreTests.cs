using FGuard.Core.Contracts;
using FGuard.Core.Models;
using FGuard.Data;
using FGuard.Data.Repositories;
using FGuard.Data.Rules;

internal static class RuleStoreTests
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
        string dir = Path.Combine(Path.GetTempPath(), "FGuard-store-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            var legacy = new RuleRepository(dir);
            var old = new BlockRule { UserSid = "alice", AppName = "Legada" };
            legacy.Save(old);
            legacy.Log("Histórico anterior");
            string path = Path.Combine(dir, "fguard.db");
            var policy = new Policy();
            RuleCommandStore Store(string actor = "alice", Action<string>? fault = null) =>
                new(path, new Identity(actor), policy, _ => { }, fault);
            var store = Store();
            store.Migrate();
            store.Migrate();
            check(legacy.GetAll().Single().Id == old.Id && legacy.History().Single().Contains("Histórico anterior")
                && store.ReadPending().Count == 1, "Migração preserva legado e histórico");
            var draft = new RuleDraft("Teste", @"C:\Apps\test.exe", new(8,0), new(18,0), [DayOfWeek.Monday], "", true);
            var create = new CreateRuleRequest(1, Guid.NewGuid(), Guid.NewGuid(), draft);
            check(new RuleCommandStore(path, new Identity("alice")).Execute(create).Code == RuleResultCode.Unauthorized,
                "Persistência nega sem política");
            var results = Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Store().Execute(create)))).GetAwaiter().GetResult();
            check(results.All(r => r.Code == RuleResultCode.Persisted && r.Revision == 1)
                && store.ReadPending().Count == 2, "Repetições concorrentes produzem um efeito");
            check(store.Execute(create with { Draft = draft with { AppName = "Outro" } }).Code == RuleResultCode.Rejected,
                "RequestId divergente rejeitado");
            var edit = new EditRuleRequest(1, Guid.NewGuid(), create.RuleId, 1, draft with { AppName = "Editada" });
            check(store.Execute(edit).Revision == 2, "Edição avança revisão");
            check(store.Execute(edit with { RequestId = Guid.NewGuid() }).Code == RuleResultCode.Conflict,
                "Conflito não sobrescreve");
            var disable = new SetRuleEnabledRequest(1, Guid.NewGuid(), create.RuleId, 2, false);
            check(store.Execute(disable).Revision == 3, "Habilitação versionada");
            var deletion = new DeleteRuleRequest(1, Guid.NewGuid(), create.RuleId, 3);
            check(store.Execute(deletion).Revision == 4 && legacy.GetAll().Count == 1, "Exclusão remove da listagem");
            var pending = Store().ReadPending().Single(p => p.RuleId == create.RuleId && p.Revision == 4);
            check(pending.Deleted && pending.PreviousJson!.Contains("Editada"), "Outbox reaberta preserva remoção");
            check(Store("bob").Execute(new GetRequestResult(1, create.RequestId)).Code == RuleResultCode.UnknownOutcome
                && store.Execute(new GetRequestResult(1, create.RequestId)).Code == RuleResultCode.Persisted,
                "Consulta isolada por identidade");
            var failed = new CreateRuleRequest(1, Guid.NewGuid(), Guid.NewGuid(), draft);
            bool thrown = false;
            try { Store(fault: point => { if (point == "history") throw new IOException("falha simulada"); }).Execute(failed); }
            catch (IOException) { thrown = true; }
            check(thrown && store.Execute(new GetRequestResult(1, failed.RequestId)).Code == RuleResultCode.UnknownOutcome
                && !store.ReadPending().Any(p => p.RuleId == failed.RuleId)
                && legacy.GetAll().Count == 1, "Rollback não deixa regra ou pendência");
            using (var locked = new SqliteConnection(path, create: false))
            {
                locked.Query("BEGIN IMMEDIATE");
                var blocked = new CreateRuleRequest(1, Guid.NewGuid(), Guid.NewGuid(), draft);
                bool failedWrite = false;
                try { store.Execute(blocked); } catch (InvalidOperationException) { failedWrite = true; }
                finally { locked.Query("ROLLBACK"); }
                check(failedWrite && store.Execute(new GetRequestResult(1, blocked.RequestId)).Code == RuleResultCode.UnknownOutcome,
                    "Banco ocupado não confirma sucesso");
            }
        }
        finally
        {
            string full = Path.GetFullPath(dir);
            if (Path.GetDirectoryName(full) == Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
                && Path.GetFileName(full).StartsWith("FGuard-store-test-")) Directory.Delete(full, true);
        }
    }
}
