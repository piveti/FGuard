using FGuard.Core.Models;
using FGuard.Core.Services;
using FGuard.Data.Repositories;
using FGuard.Data.Services;

int count = 0;
void Check(bool condition, string label)
{
    if (!condition) throw new Exception("FAIL: " + label);
    Console.WriteLine("PASS: " + label);
    count++;
}
var rule = new BlockRule { AppName = "Teste", StartTime = new(8, 0), EndTime = new(18, 0),
    Days = [DayOfWeek.Monday], Message = "Foco", UserSid = "S-1-5-21-1" };
var monday = new DateTime(2026, 12, 14);
Check(!RuleEvaluator.IsActive(rule, monday.AddHours(7)), "Antes do início");
Check(RuleEvaluator.IsActive(rule, monday.AddHours(8)), "Início inclusivo");
Check(RuleEvaluator.IsActive(rule, monday.AddHours(17)), "Dentro do horário");
Check(!RuleEvaluator.IsActive(rule, monday.AddHours(18)), "Fim exclusivo");
Check(!RuleEvaluator.IsActive(rule, monday.AddDays(1).AddHours(10)), "Outro dia");
rule.Enabled = false;
Check(!RuleEvaluator.IsActive(rule, monday.AddHours(10)), "Desativada");
rule.Enabled = true;
rule.StartTime = new(22, 0); rule.EndTime = new(6, 0);
Check(RuleEvaluator.IsActive(rule, monday.AddHours(23)), "Virada de dia");
Check(RuleEvaluator.IsActive(rule, monday.AddDays(1).AddHours(3)), "Dia seguinte");
Check(!RuleEvaluator.IsActive(rule, monday.AddDays(1).AddHours(6)), "Fim da madrugada");
Check(!RuleEvaluator.IsActive(rule, monday.AddHours(3)), "Madrugada anterior");
rule.EndTime = rule.StartTime;
Check(!RuleEvaluator.IsActive(rule, monday.AddHours(23)), "Horários iguais");
Check(!SafetyState.ShouldSynchronize("Block", "true"), "Emergência impede sincronização");
Check(!SafetyState.ShouldSynchronize("inválido", "false"), "Modo inválido simula");
Check(SafetyState.ShouldSynchronize("Block", "false"), "Bloqueio explícito");
if (OperatingSystem.IsWindows())
{
    string dir = Path.Combine(Path.GetTempPath(), "FGuard-test-" + Guid.NewGuid());
    try
    {
        var repo = new RuleRepository(dir);
        repo.SetState("emergency", "true");
        var reopened = new RuleRepository(dir);
        Check(!SafetyState.ShouldSynchronize("Block", reopened.GetState("emergency")), "Emergência persiste");
        string protectedDir = Path.Combine(dir, "Windows");
        Directory.CreateDirectory(protectedDir);
        string protectedFile = Path.Combine(protectedDir, "system.exe");
        File.WriteAllText(protectedFile, "");
        bool rejected = false;
        try { TargetValidator.Validate(protectedFile, protectedDir, Path.Combine(dir, "FGuard")); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "Caminho protegido rejeitado");
        repo.Save(rule);
        Check(repo.GetAll().Single().Message == "Foco", "SQLite grava e lê");
        rule.Message = "Atualizada"; repo.Save(rule);
        Check(repo.GetAll().Single().Message == "Atualizada", "SQLite atualiza");
        repo.RecordEvent("test", "Tentativa"); repo.RecordEvent("test", "Duplicada");
        Check(repo.History().Count == 1, "Evento sem duplicação");
        repo.Delete(rule.Id);
        Check(repo.GetAll().Count == 0, "SQLite exclui");
        var emptyOverview = new OverviewSnapshotReader(dir).Read("S-1-5-21-1");
        Check(emptyOverview.StoreAvailable && emptyOverview.Rules.Count == 0, "Visão geral distingue armazenamento vazio de indisponível");

        string uninitialized = Path.Combine(dir, "not-initialized");
        var unavailable = new OverviewSnapshotReader(uninitialized).Read("S-1-5-21-1");
        Check(!unavailable.StoreAvailable && !Directory.Exists(uninitialized), "Visão geral não cria armazenamento ausente");
        string incomplete = Path.Combine(dir, "incomplete");
        Directory.CreateDirectory(incomplete);
        string incompleteDatabase = Path.Combine(incomplete, "fguard.db");
        File.WriteAllBytes(incompleteDatabase, []);
        bool incompleteReadFailed = false;
        try { _ = new OverviewSnapshotReader(incomplete).Read("S-1-5-21-1"); }
        catch (Exception) { incompleteReadFailed = true; }
        Check(incompleteReadFailed && new FileInfo(incompleteDatabase).Length == 0,
            "Visão geral não cria schema em arquivo SQLite incompleto");

        repo.Save(rule);
        repo.Save(new BlockRule { Id = "other-user", UserSid = "S-1-5-21-2", AppName = "Outra conta" });
        repo.SetState("mode", "Audit");
        repo.SetState("heartbeat", DateTimeOffset.Now.ToString("O"));
        repo.SetState("status", "Auditoria: 1 regra(s) ativa(s).");
        var overview = new OverviewSnapshotReader(dir).Read("S-1-5-21-1");
        Check(overview.StoreAvailable && overview.Rules.Count == 1, "Visão geral filtra regras do usuário atual");
        Check(overview.ConfiguredMode == "Audit" && overview.Heartbeat is not null, "Visão geral lê modo e heartbeat persistidos");
        Check(overview.WorkerStatus == "Auditoria: 1 regra(s) ativa(s).", "Visão geral lê status reportado pelo Worker");
        bool readOnlyWriteRejected = false;
        try { new RuleRepository(dir, readOnly: true).SetState("mode", "Block"); }
        catch (InvalidOperationException) { readOnlyWriteRejected = true; }
        Check(readOnlyWriteRejected && new RuleRepository(dir).GetState("mode") == "Audit",
            "Acesso de leitura da interface não permite gravar estado");
    }
    finally
    {
        string full = Path.GetFullPath(dir);
        string parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        if (Path.GetDirectoryName(full) == parent && Path.GetFileName(full).StartsWith("FGuard-test-") && Directory.Exists(full))
            Directory.Delete(full, true);
    }
}
var draft = new FGuard.Core.Contracts.RuleDraft("Teste", @"C:\Apps\teste.exe", new(8, 0), new(18, 0),
    [DayOfWeek.Monday], "", true);
var request = new FGuard.Core.Contracts.CreateRuleRequest(1, Guid.NewGuid(), Guid.NewGuid(), draft);
var storedRule = new BlockRule { AppName = "Original", Days = [DayOfWeek.Monday] };
var copiedDraft = FGuard.Core.Contracts.RuleDraft.FromRule(storedRule);
storedRule.Days.Clear();
Check(copiedDraft.Days.Length == 1, "Rascunho independente da regra");
Check(FGuard.Core.Contracts.RuleRequestValidation.Validate(request) is null, "Contrato válido");
Check(FGuard.Core.Contracts.RuleRequestValidation.Validate(request with { ProtocolVersion = 2 })
    == FGuard.Core.Contracts.RuleResultCode.UnsupportedVersion, "Versão rejeitada");
Check(FGuard.Core.Contracts.RuleRequestValidation.Validate(request with { RequestId = Guid.Empty })
    == FGuard.Core.Contracts.RuleResultCode.InvalidRequest, "RequestId obrigatório");
Check(FGuard.Core.Contracts.RuleRequestValidation.Validate(request with { Draft = draft with { EndTime = draft.StartTime } })
    == FGuard.Core.Contracts.RuleResultCode.InvalidRequest, "Agenda inválida");
var identity = new TestIdentity();
Check(!new FGuard.Core.Contracts.RuleAuthorization(identity).IsAllowed(request, null), "Negação padrão");
var authorization = new FGuard.Core.Contracts.RuleAuthorization(identity, new TestPolicy());
Check(authorization.IsAllowed(request, null), "Política explícita permite criação");
var delete = new FGuard.Core.Contracts.DeleteRuleRequest(1, Guid.NewGuid(), Guid.NewGuid(), 1);
Check(!authorization.IsAllowed(delete, null) && !authorization.IsAllowed(delete, "outro"), "Proprietário verificado");
Check(FGuard.Core.Contracts.RuleLifecycle.AfterResult(FGuard.Core.Contracts.RuleResultCode.UnknownOutcome)
    == FGuard.Core.Contracts.EditorState.UnknownOutcome, "Timeout não confirma rollback");
var evidence = new FGuard.Core.Contracts.PolicyEvidence(1, FGuard.Core.Contracts.RuleOperatingMode.Block,
    "janela", DateTimeOffset.UtcNow, FGuard.Core.Contracts.PolicyObservationState.Verified);
Check(FGuard.Core.Contracts.RuleLifecycle.EvaluateEvidence(evidence, 2, evidence.Mode, "janela", DateTimeOffset.UtcNow,
    TimeSpan.FromMinutes(1)) == FGuard.Core.Contracts.PolicyObservationState.Stale, "Revisão antiga não confirma política");
Check(FGuard.Core.Contracts.RuleLifecycle.EvaluateEvidence(null, 1, evidence.Mode, "janela", DateTimeOffset.UtcNow,
    TimeSpan.FromMinutes(1)) == FGuard.Core.Contracts.PolicyObservationState.Unknown, "Sem evidência é desconhecido");
if (OperatingSystem.IsWindows()) RuleStoreTests.Run(Check);
if (OperatingSystem.IsWindows()) PipeTests.Run(Check);
if (OperatingSystem.IsWindows()) ReconciliationTests.Run(Check);
if (OperatingSystem.IsWindows())
{
    try { EndToEndTests.Run(Check); }
    catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; return; }
}
SubmissionTests.Run(Check);
Console.WriteLine($"{count} testes passaram.");

sealed class TestIdentity : FGuard.Core.Contracts.IRequestIdentityProvider
{
    public string GetAuthenticatedSid() => "test-user";
}
sealed class TestPolicy : FGuard.Core.Contracts.IRuleAuthorizationPolicy
{
    public bool Allows(string sid, FGuard.Core.Contracts.RuleRequest request, string? owner) =>
        request is FGuard.Core.Contracts.CreateRuleRequest || sid == owner;
}
