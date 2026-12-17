using FGuard.Data;
using FGuard.Data.Repositories;
using FGuard.Data.Reconciliation;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

public sealed class Worker(ILogger<Worker> logger) : BackgroundService
{
    internal static ReconciliationEngine CreateEngine(string path) =>
        new(new ReconcileStore(path), new WindowsReconciliationPolicy(),
            async token => (IDisposable)await PolicyGate.AcquireAsync(token), () => EmergencyLatch.IsSet,
            allowApply: false);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string path = Path.Combine(RuleRepository.DataDirectory, "fguard.db");
        var engine = CreateEngine(path);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await engine.RunOnceAsync(stoppingToken);
                var repo = new RuleRepository();
                repo.SetState("status", "Reconciliação consultiva. Aplicação automática desativada.");
                repo.SetState("heartbeat", DateTimeOffset.Now.ToString("O"));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Reconciliação indisponível. Verifique o schema e a política local.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
