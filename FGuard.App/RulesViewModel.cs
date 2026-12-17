using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Security.Principal;
using FGuard.Data.Journal;
using FGuard.App.Services;
using FGuard.Core.Contracts;
using FGuard.Core.Models;
using FGuard.Core.Services;
using FGuard.Data.Transport;

namespace FGuard.App;

public sealed class RulesViewModel : INotifyPropertyChanged
{
    private readonly IRuleChannel channel;
    private readonly RuleSubmissionTracker submissions = new();
    private JournalCoordinator? journal;
    private IReadOnlyList<JournalEntry> pendingEntries = [];
    public IReadOnlyList<JournalEntry> PendingEntries => pendingEntries;
    private bool busy, allowed;
    private int? next;
    private string activeSearch = "";
    private bool? activeFilter;
    private string status = "Aguardando consulta.", reason = "Capacidade não confirmada.";
    private RuleOperatingMode mode;
    private EmergencyState emergency;
    private RuleDisplay? selected;
    public ObservableCollection<RuleDisplay> Items { get; } = [];
    public IReadOnlyList<string> Filters { get; } = ["Todas", "Habilitadas", "Desabilitadas"];
    public string Search { get; set; } = "";
    public string Filter { get; set; } = "Todas";
    public bool Busy { get => busy; private set { busy = value; Changed(); Changed(nameof(CanMutate)); Changed(nameof(CanAct)); Changed(nameof(CanRetry)); Changed(nameof(HasNext)); } }
    public bool CanMutate => allowed && !Busy;
    public bool CanAct => CanMutate && HasSelection;
    public bool HasNext => next.HasValue && !Busy;
    public bool HasSelection => Selected is not null;
    public RuleDisplay? Selected { get => selected; set { selected = value; Changed(); Changed(nameof(HasSelection)); Changed(nameof(CanAct)); } }
    public string Status { get => status; private set { status = value; Changed(); } }
    public string MutationReason { get => reason; private set { reason = value; Changed(); } }
    public string Context => $"Modo configurado · {mode switch { RuleOperatingMode.Simulation => "Simulação", RuleOperatingMode.Audit => "Auditoria", RuleOperatingMode.Block => "Bloqueio", _ => "Desconhecido" }}     Emergência · {emergency switch { EmergencyState.Clear => "Não registrada", EmergencyState.Set => "Registrada", _ => "Desconhecida" }}";
    public bool HasPending => submissions.Pending.Count > 0 || pendingEntries.Count > 0;
    public bool CanRetry => CanMutate && pendingEntries.Count > 0;
    public void NotifyPending() { Changed(nameof(HasPending)); Changed(nameof(CanRetry)); }
    public event Action? NewDraftRequested;
    public void RequestNewDraft() => NewDraftRequested?.Invoke();
    public RulesViewModel(IRuleChannel? channel = null) => this.channel = channel ?? new RuleChannel();

    public async Task LoadAsync(bool append = false)
    {
        if (Busy || append && !next.HasValue) return;
        int offset = append ? next!.Value : 0;
        Busy = true;
        allowed = false;
        journal = null;
        pendingEntries = [];
        Changed(nameof(HasPending));
        MutationReason = "Capacidade não confirmada.";
        Status = "Consultando regras…";
        try
        {
            if (!append)
            {
                activeSearch = Search.Trim();
                activeFilter = Filter == "Habilitadas" ? true : Filter == "Desabilitadas" ? false : null;
            }
            var reply = await channel.SendAsync(new ListRulesRequest(1, Guid.NewGuid(), offset, 20, activeSearch, activeFilter), CancellationToken.None);
            if (reply.Status != PipeStatus.Result || reply.Result?.Page is not { } page)
            {
                Items.Clear(); Selected = null; next = null;
                mode = RuleOperatingMode.Unknown; emergency = EmergencyState.Unknown; Changed(nameof(Context));
                Status = reply.Status == PipeStatus.Unauthorized || reply.Result?.Code == RuleResultCode.Unauthorized
                    ? "Acesso negado à listagem." : reply.Status == PipeStatus.Unavailable
                    ? "Serviço indisponível." : "Não foi possível consultar as regras.";
                return;
            }
            if (!append) { Items.Clear(); Selected = null; }
            foreach (var item in page.Items) Items.Add(new(item));
            next = page.NextOffset;
            mode = page.Mode; emergency = page.Emergency; Changed(nameof(Context));
            if (page.ServiceInstanceId is { } instance && instance != Guid.Empty &&
                channel is RuleChannel { ExpectedServerSid: { Length: > 0 } server })
            {
                using var identity = WindowsIdentity.GetCurrent();
                if (identity.User?.Value is { } client)
                {
                    var binding = new ClientBinding(client, server, instance, "FGuard.Rules.v1");
                    journal = new JournalCoordinator(new ClientJournal(), binding, async request =>
                    {
                        var response = await channel.SendAsync(request, CancellationToken.None);
                        return response.Status == PipeStatus.Result && response.Result is { } result ? result.Code
                            : throw new System.IO.IOException("Canal indisponível.");
                    });
                    try
                    {
                        foreach (var entry in journal.Pending()) await journal.ResolveAsync(entry);
                        pendingEntries = journal.Pending();
                        NotifyPending();
                    }
                    catch (Exception)
                    {
                        journal = null;
                        MutationReason = "Diário local indisponível. Mutações bloqueadas.";
                    }
                }
            }
            allowed = page.MutationsAllowed && journal is not null;
            MutationReason = page.MutationReason;
            if (page.MutationsAllowed && journal is null) MutationReason = "Diário ou identidade do serviço indisponível.";
            Status = Items.Count == 0 ? (Search.Length > 0 || Filter != "Todas" ? "Nenhum resultado para o filtro." : "Nenhuma regra cadastrada.")
                : $"{Items.Count} regra(s) carregada(s).";
        }
        catch (Exception) { Items.Clear(); Selected = null; next = null; Status = "Falha ao consultar o serviço."; }
        finally { Busy = false; Changed(nameof(CanMutate)); }
    }

    public async Task<(bool Saved, string Message)> SubmitAsync(RuleRequest template)
    {
        if (!CanMutate || journal is null) return (false, MutationReason);
        Busy = true;
        try
        {
            var request = submissions.Prepare(template);
            var code = await journal.SendAsync(request, true);
            submissions.Complete(request.RequestId, code);
            pendingEntries = journal.Pending();
            NotifyPending();
            if (code == RuleResultCode.Unauthorized) { allowed = false; MutationReason = "Autorização negada pelo serviço."; }
            return code switch
            {
                RuleResultCode.Persisted => (true, "Alteração persistida. Consulte a observação da política."),
                RuleResultCode.Conflict => (false, "Conflito de revisão. Recarregue a regra antes de editar novamente."),
                RuleResultCode.Unauthorized => (false, "Acesso negado pelo serviço."),
                RuleResultCode.UnknownOutcome => (false, "Resultado desconhecido. Consulte ou repita a mesma solicitação."),
                _ => (false, "Solicitação rejeitada.")
            };
        }
        catch (Exception) { Changed(nameof(HasPending)); return (false, "Resultado desconhecido. Consulte a solicitação."); }
        finally { Busy = false; Changed(nameof(CanMutate)); }
    }

    public async Task ResolveAsync()
    {
        if (Busy || !HasPending) return;
        Busy = true;
        try
        {
            if (journal is not null)
            {
                foreach (var entry in journal.Pending()) await journal.ResolveAsync(entry);
                pendingEntries = journal.Pending();
            }
            foreach (var request in submissions.Pending)
            {
                if (pendingEntries.Any(e => e.RequestId == request.RequestId)) continue;
                var confirmed = journal?.Entries().FirstOrDefault(e => e.RequestId == request.RequestId && e.State == JournalState.Confirmed);
                if (confirmed?.Result is { } code) submissions.Complete(request.RequestId, code);
            }
            Status = HasPending ? "Ainda há resultados não confirmados." : "Resultados consultados.";
        }
        catch { Status = "Consulta indisponível. Solicitações preservadas nesta sessão."; }
        finally { Busy = false; NotifyPending(); }
        if (!HasPending) await LoadAsync();
    }

    public async Task RetryAsync(JournalEntry entry)
    {
        if (!CanMutate || journal is null) return;
        Busy = true;
        try
        {
            var code = await journal.RetryAsync(entry, true);
            submissions.Complete(entry.RequestId, code);
            pendingEntries = journal.Pending();
            Status = code == RuleResultCode.Persisted ? "Persistência confirmada." : "Resultado ainda não confirmado ou solicitação rejeitada.";
        }
        catch { Status = "Falha no diário. Consulte novamente antes de reenviar."; }
        finally { Busy = false; NotifyPending(); }
    }

    public static string Schedule(RuleListItem item) =>
        $"{string.Join(", ", item.Draft.Days.Select(d => System.Globalization.CultureInfo.GetCultureInfo("pt-BR").DateTimeFormat.GetAbbreviatedDayName(d)))} · {item.Draft.StartTime:HH:mm}–{item.Draft.EndTime:HH:mm}";
    public static string Observation(RuleListItem item) => item.Observation is { } o
        ? $"{o.State} · {o.ObservedAt.ToLocalTime():dd/MM HH:mm}" : "Sem observação";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed class RuleDisplay(RuleListItem item) : INotifyPropertyChanged
{
    public RuleListItem Item => item;
    public string Name => Item.Draft.AppName;
    public string Path => Item.Draft.ExecutablePath;
    public string Schedule => $"{RulesViewModel.Schedule(Item)} · {WindowState}";
    private string WindowState => !Item.Draft.Enabled ? "Desabilitada" :
        FGuard.Core.Services.RuleEvaluator.IsActive(ToRule(), DateTime.Now) ? "Na janela" : "Fora da janela";
    private BlockRule ToRule() => new() { AppName = Item.Draft.AppName, ExecutablePath = Item.Draft.ExecutablePath,
        StartTime = Item.Draft.StartTime, EndTime = Item.Draft.EndTime, Days = [.. Item.Draft.Days], Enabled = Item.Draft.Enabled };
    public string Enabled => Item.Draft.Enabled ? "Habilitada" : "Desabilitada";
    public string Revision => $"Revisão {Item.Revision}";
    public string Observation
    {
        get
        {
            if (Item.Observation is not { } o) return "Sem observação";
            var now = DateTimeOffset.Now;
            string window = $"{now.LocalDateTime:yyyy-MM-dd}|{TimeZoneInfo.Local.GetUtcOffset(now.LocalDateTime)}|{FGuard.Core.Services.RuleEvaluator.IsActive(ToRule(), now.LocalDateTime)}";
            var state = o.Revision != Item.Revision || o.ObservedAt > now || now - o.ObservedAt > TimeSpan.FromMinutes(2) || o.Window != window
                ? PolicyObservationState.Stale : o.State;
            if (state == PolicyObservationState.Verified && o.Mode != RuleOperatingMode.Block)
                state = PolicyObservationState.Unknown;
            string label = state switch
            {
                PolicyObservationState.Verified => "Configuração compatível",
                PolicyObservationState.RemovalVerified => "Ausência observada",
                PolicyObservationState.RemovalPending => "Remoção pendente",
                PolicyObservationState.Pending => "Pendente",
                PolicyObservationState.Synchronizing => "Em consulta",
                PolicyObservationState.Failed => "Falha",
                PolicyObservationState.Diverged => "Divergente",
                PolicyObservationState.Stale => "Obsoleta",
                _ => "Desconhecida"
            };
            return $"{label} · {o.ObservedAt.ToLocalTime():dd/MM HH:mm}";
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public void RefreshTime() { PropertyChanged?.Invoke(this, new(nameof(Schedule))); PropertyChanged?.Invoke(this, new(nameof(Observation))); }
}
