using FGuard.Core.Models;
using FGuard.Core.Services;
using FGuard.Data.Repositories;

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
    }
    finally
    {
        string full = Path.GetFullPath(dir);
        string parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        if (Path.GetDirectoryName(full) == parent && Path.GetFileName(full).StartsWith("FGuard-test-") && Directory.Exists(full))
            Directory.Delete(full, true);
    }
}
Console.WriteLine($"{count} testes passaram.");
