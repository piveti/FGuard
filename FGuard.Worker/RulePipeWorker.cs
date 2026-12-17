using System.Security.Principal;
using FGuard.Core.Contracts;
using FGuard.Data.Repositories;
using FGuard.Data.Rules;
using FGuard.Data.Reconciliation;
using FGuard.Data.Transport;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

public sealed class RulePipeWorker(ILogger<RulePipeWorker> logger) : BackgroundService
{
    private sealed class CapturedIdentity(string sid) : IRequestIdentityProvider
    {
        public string GetAuthenticatedSid() => sid;
    }
    private sealed class QueryPolicy : IRuleAuthorizationPolicy
    {
        public bool Allows(string sid, RuleRequest request, string? owner) =>
            request is GetRequestResult or GetRuleObservation or ListRulesRequest && sid == owner;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsWindows()) return;
        string? server = Environment.GetEnvironmentVariable("FGUARD_PIPE_SERVER_SID");
        string? client = Environment.GetEnvironmentVariable("FGUARD_PIPE_CLIENT_SID");
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(client)) return;
        try
        {
            Guid? instance = Guid.TryParse(Environment.GetEnvironmentVariable("FGUARD_SERVICE_INSTANCE_ID"), out var parsed)
                && parsed != Guid.Empty ? parsed : null;
            // Require a dedicated account. Built-in shared identities cannot authenticate this service.
            if (!(server.StartsWith("S-1-5-80-", StringComparison.Ordinal) || server.StartsWith("S-1-5-21-", StringComparison.Ordinal)))
                throw new UnauthorizedAccessException("Conta dedicada exigida.");
            if (server == client || client == "S-1-5-18" || client == "S-1-5-32-544")
                throw new UnauthorizedAccessException("Identidades distintas exigidas.");
            string database = Path.Combine(RuleRepository.DataDirectory, "fguard.db");
            if (!RuleCommandStore.HasSupportedSchema(database))
                throw new InvalidOperationException("Schema de regras incompatível. Migração explícita necessária.");
            var pipe = new RulePipeServer("FGuard.Rules.v1", server, client, (sid, request) =>
            {
                if (request.ServiceInstanceId is { } requested && requested != instance)
                    return new(request.RequestId, RuleResultCode.Unauthorized);
                if (request is ListRulesRequest list)
                {
                    var pageResult = new ReconcileStore(database).List(list, new CapturedIdentity(sid),
                        new QueryPolicy(), Worker.CreateEngine(database).Current, FGuard.Data.EmergencyLatch.IsSet);
                    return pageResult.Page is { } page ? pageResult with { Page = page with { ServiceInstanceId = instance } } : pageResult;
                }
                if (request is GetRuleObservation observation)
                    return new ReconcileStore(database).Query(observation, new CapturedIdentity(sid),
                        new QueryPolicy(), Worker.CreateEngine(database).Current);
                var store = new RuleCommandStore(database,
                    new CapturedIdentity(sid), new QueryPolicy());
                var result = store.Execute(request);
                logger.LogInformation("Solicitação {RequestId} {Operation} {Result}", request.RequestId, request.GetType().Name, result.Code);
                return result;
            });
            await pipe.RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Canal de regras indisponível.");
        }
    }
}
