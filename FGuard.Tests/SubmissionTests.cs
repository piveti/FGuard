using FGuard.Core.Contracts;

internal static class SubmissionTests
{
    public static void Run(Action<bool, string> check)
    {
        var tracker = new RuleSubmissionTracker();
        var draft = new RuleDraft("Teste", @"C:\Apps\test.exe", new(22, 0), new(6, 0),
            [DayOfWeek.Monday], "", true);
        var template = new CreateRuleRequest(1, Guid.Empty, Guid.NewGuid(), draft);
        int calls = 0;
        Guid first = Guid.Empty;
        Task<RuleResultCode> Send(RuleRequest request)
        {
            calls++;
            if (first == Guid.Empty) first = request.RequestId;
            else check(first == request.RequestId, "Reenvio conserva RequestId");
            return Task.FromResult(RuleResultCode.UnknownOutcome);
        }
        var blocked = tracker.SendAsync(false, template, Send).GetAwaiter().GetResult();
        check(blocked == RuleResultCode.Unauthorized && calls == 0, "Capacidade bloqueada não envia");
        tracker.SendAsync(true, template, Send).GetAwaiter().GetResult();
        tracker.SendAsync(true, template, Send).GetAwaiter().GetResult();
        check(tracker.Pending.Count == 1, "Resultado desconhecido preservado");
        tracker.SendAsync(true, template, _ => Task.FromResult(RuleResultCode.Unauthorized)).GetAwaiter().GetResult();
        check(tracker.Pending.Count == 1, "Autorização revogada não resolve tentativa anterior");
        tracker.SendAsync(true, template with { Draft = draft with { AppName = "Alterado" } },
            _ => Task.FromResult(RuleResultCode.UnknownOutcome)).GetAwaiter().GetResult();
        check(tracker.Pending.Count == 2, "Conteúdo alterado preserva solicitação anterior");
        tracker.Complete(first, RuleResultCode.Persisted);
        check(tracker.Pending.Count == 1, "Persistência resolve somente solicitação correspondente");
        var edit = new EditRuleRequest(1, Guid.Empty, template.RuleId, 2, draft);
        var conflict = tracker.SendAsync(true, edit, _ => Task.FromResult(RuleResultCode.Conflict)).GetAwaiter().GetResult();
        check(conflict == RuleResultCode.Conflict && tracker.Pending.Count == 1, "Conflito não simula persistência");
    }
}
