using System.Security.Principal;
using System.Text.Json;
using FGuard.Core.Models;
using FGuard.Data;
using FGuard.Data.Repositories;

try
{
    using var identity = WindowsIdentity.GetCurrent();
    if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        throw new UnauthorizedAccessException("Execute como administrador.");
    if (args.Length == 0)
    {
        Console.WriteLine("1 Simulação | 2 Auditoria | 3 Bloqueio | 4 Consultar | 5 Emergência | 6 Restaurar");
        string? choice = Console.ReadLine();
        args = choice switch
        {
            "1" => ["simulation"], "2" => ["audit"], "3" => ["block"],
            "4" => ["list"], "5" => ["emergency"],
            "6" => ["restore", ReadBackup()], _ => throw new OperationCanceledException()
        };
    }
    static string ReadBackup() { Console.Write("Caminho do backup: "); return Console.ReadLine() ?? ""; }
    string command = args[0].ToLowerInvariant();
    using var gate = await PolicyGate.AcquireAsync(CancellationToken.None);
    async Task<JsonDocument> Policy(object request) => JsonDocument.Parse(await PolicyCommand.RunAsync(
        Path.Combine(AppContext.BaseDirectory, "Reconcile.ps1"), JsonSerializer.Serialize(request), CancellationToken.None));
    async Task Remove()
    {
        using var result = await Policy(new { action = "remove" });
        Console.WriteLine(result.RootElement.GetProperty("status").GetString());
    }
    void Confirm(string word)
    {
        Console.Write($"Digite {word} para confirmar: ");
        if (Console.ReadLine() != word) throw new OperationCanceledException("Operação cancelada.");
    }
    if (command is "emergency" or "remove")
    {
        EmergencyLatch.Set();
        Exception? databaseError = null;
        try
        {
            var emergencyRepo = new RuleRepository();
            emergencyRepo.SetState("emergency", "true");
            emergencyRepo.SetState("mode", "Simulation");
        }
        catch (Exception ex) { databaseError = ex; }
        await Remove();
        if (databaseError is not null)
            throw new IOException("Regras removidas e trava persistida, mas SQLite falhou.", databaseError);
        new RuleRepository().Log("[Admin] Emergência ativa; regras locais FGuard removidas.");
        return 0;
    }
    if (command == "list" || command == "export")
    {
        using var result = await Policy(new { action = "list" });
        string own = result.RootElement.GetProperty("owned").GetRawText();
        if (command == "export")
        {
            if (args.Length != 2) throw new ArgumentException("export arquivo.json");
            File.WriteAllText(args[1], own);
        }
        else Console.WriteLine(own);
        return 0;
    }
    var repo = new RuleRepository();
    switch (command)
    {
        case "restore":
            if (args.Length != 2) throw new ArgumentException("restore caminho.policy.json");
            Confirm("RESTAURAR");
            EmergencyLatch.Set();
            repo.SetState("emergency", "true");
            repo.SetState("mode", "Simulation");
            using (var result = await Policy(new { action = "restore", backup = Path.GetFullPath(args[1]) }))
                Console.WriteLine(result.RootElement.GetProperty("status").GetString());
            repo.Log("[Admin] Backup restaurado para regras FGuard; sincronização suspensa.");
            break;
        case "simulation":
        case "audit":
        case "block":
            if (command == "block") Confirm("BLOQUEAR");
            EmergencyLatch.Set();
            repo.SetState("emergency", "true");
            repo.SetState("mode", "Simulation");
            await Remove();
            repo.SetState("mode", command == "block" ? "Block" : command == "audit" ? "Audit" : "Simulation");
            repo.SetState("emergency", "false");
            EmergencyLatch.Clear();
            repo.Log("[Admin] Modo alterado: " + command);
            break;
        default: throw new ArgumentException("Comandos: list, export arquivo, emergency, restore backup, simulation, audit, block.");
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("Falha: " + ex.Message);
    return 1;
}

