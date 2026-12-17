using System.Text.Json;
using FGuard.Core.Models;
using FGuard.Core.Services;
using FGuard.Data;
using FGuard.Data.Repositories;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

public sealed class Worker(ILogger<Worker> logger, WorkerOptions options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        bool inspected = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var repo = new RuleRepository();
                using var gate = await PolicyGate.AcquireAsync(stoppingToken);
                var active = repo.GetAll().Where(r => RuleEvaluator.IsActive(r, DateTime.Now)).ToArray();
                var mode = SafetyState.Mode(repo.GetState("mode"));
                bool emergency = EmergencyLatch.IsSet || repo.GetState("emergency") == "true";
                string status = emergency ? "Emergência ativa." : $"{mode}: {active.Length} regra(s) ativa(s).";
                if (!inspected || emergency || mode == PolicyMode.Simulation)
                {
                    string snapshot = await PolicyCommand.RunAsync(Path.Combine(AppContext.BaseDirectory, "Reconcile.ps1"),
                        JsonSerializer.Serialize(new { action = "list" }), stoppingToken);
                    using var policy = JsonDocument.Parse(snapshot);
                    int count = policy.RootElement.GetProperty("owned").GetArrayLength();
                    if ((emergency || mode == PolicyMode.Simulation) && count > 0)
                        status += $" Atenção: {count} regra(s) local(is) persistente(s). Use a recuperação.";
                    inspected = true;
                }
                if (!emergency && SafetyState.ShouldSynchronize(repo.GetState("mode"), repo.GetState("emergency")))
                {
                    var rules = mode == PolicyMode.Block ? active : Array.Empty<BlockRule>();
                    string json = await PolicyCommand.RunAsync(Path.Combine(AppContext.BaseDirectory, "Reconcile.ps1"),
                        JsonSerializer.Serialize(new { action = "sync", rules }), stoppingToken);
                    using var result = JsonDocument.Parse(json);
                    status = result.RootElement.GetProperty("status").GetString()!;
                    if (result.RootElement.TryGetProperty("backup", out var backup) && backup.ValueKind == JsonValueKind.String)
                        status += " Backup: " + backup.GetString();
                    foreach (var ev in result.RootElement.GetProperty("events").EnumerateArray())
                    {
                        string kind = ev.GetProperty("kind").GetString()!;
                        repo.RecordEvent(ev.GetProperty("key").GetString()!, $"[{(kind == "Block" ? "Tentativa" : "Auditoria")}] {ev.GetProperty("id").GetString()}");
                    }
                }
                else if (!emergency && mode == PolicyMode.Simulation && options.Enforce)
                    status += " Imposição antiga ignorada. Use a ferramenta administrativa.";
                foreach (var r in active)
                    repo.RecordEvent($"prediction:{r.Id}:{DateTime.Today:yyyyMMdd}:{r.StartTime}", $"[Prevista] {r.AppName}");
                repo.SetState("status", status);
                repo.SetState("heartbeat", DateTimeOffset.Now.ToString("O"));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Falha de sincronização; política pode permanecer ativa.");
                try { new RuleRepository().SetState("status", "Falha; use FGuard.Recovery: " + ex.Message); }
                catch (Exception dbError) { logger.LogError(dbError, "SQLite indisponível"); }
            }
            try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}

