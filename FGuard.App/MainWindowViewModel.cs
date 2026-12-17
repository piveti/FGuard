using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Windows.Input;
using FGuard.Core.Models;
using FGuard.Core.Services;
using FGuard.Data.Services;

namespace FGuard.App;

/// <summary>Live overview state backed by the existing FGuard SQLite store.</summary>
public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private static readonly TimeSpan HeartbeatFreshness = TimeSpan.FromSeconds(60);
    private readonly OverviewSnapshotReader reader = new();
    private string overviewNotice = "Consultando o armazenamento local do FGuard.";
    private string serviceStatusText = "Carregando…";
    private string serviceDetailText = "Lendo o estado disponível.";
    private string serviceStateKind = "Unavailable";
    private string rulesCountText = "—";
    private string enabledCountText = "Aguardando leitura";
    private string scheduledCountText = "—";
    private string scheduledDetailText = "Aguardando leitura";
    private string modeText = "—";
    private string modeDetailText = "Aguardando leitura";
    private string workerStatusText = "Nenhum status reportado.";
    private string workerStatusNote = "Este status não comprova aplicação de política.";
    private string activityEmptyMessage = "Consultando o histórico…";
    private string rulesEmptyMessage = "Consultando as regras…";
    private bool hasRecentEvents;
    private bool hasRules;

    public ObservableCollection<RuleRow> Rules { get; } = [];
    public ObservableCollection<RecentEvent> Events { get; } = [];

    public string OverviewNotice { get => overviewNotice; private set => Set(ref overviewNotice, value); }
    public string ServiceStatusText { get => serviceStatusText; private set => Set(ref serviceStatusText, value); }
    public string ServiceDetailText { get => serviceDetailText; private set => Set(ref serviceDetailText, value); }
    public string ServiceStateKind { get => serviceStateKind; private set => Set(ref serviceStateKind, value); }
    public string RulesCountText { get => rulesCountText; private set => Set(ref rulesCountText, value); }
    public string EnabledCountText { get => enabledCountText; private set => Set(ref enabledCountText, value); }
    public string ScheduledCountText { get => scheduledCountText; private set => Set(ref scheduledCountText, value); }
    public string ScheduledDetailText { get => scheduledDetailText; private set => Set(ref scheduledDetailText, value); }
    public string ModeText { get => modeText; private set => Set(ref modeText, value); }
    public string ModeDetailText { get => modeDetailText; private set => Set(ref modeDetailText, value); }
    public string WorkerStatusText { get => workerStatusText; private set => Set(ref workerStatusText, value); }
    public string WorkerStatusNote { get => workerStatusNote; private set => Set(ref workerStatusNote, value); }
    public string ActivityEmptyMessage { get => activityEmptyMessage; private set => Set(ref activityEmptyMessage, value); }
    public string RulesEmptyMessage { get => rulesEmptyMessage; private set => Set(ref rulesEmptyMessage, value); }
    public bool HasRecentEvents { get => hasRecentEvents; private set => Set(ref hasRecentEvents, value); }
    public bool HasRules { get => hasRules; private set => Set(ref hasRules, value); }

    public ICommand NavigateCommand { get; }
    public ICommand OpenDraftCommand { get; }
    public RulesViewModel RuleArea { get; } = new();
    private bool isRules;
    public bool IsRules { get => isRules; private set { Set(ref isRules, value); Set(ref isOverview, !value, nameof(IsOverview)); } }
    private bool isOverview = true;
    public bool IsOverview => isOverview;

    public MainWindowViewModel()
    {
        NavigateCommand = new RelayCommand(parameter =>
        {
            if (parameter is not string section) return;
            IsRules = section == "Regras";
            if (IsRules) _ = RuleArea.LoadAsync();
            else if (section != "Visão geral")
                OverviewNotice = $"A área {section} ainda não está disponível. Os dados desta visão geral vêm do armazenamento existente.";
        });
        OpenDraftCommand = new RelayCommand(_ =>
        {
            IsRules = true;
            _ = RuleArea.LoadAsync();
            RuleArea.RequestNewDraft();
        });
    }

    public async Task RunRefreshLoopAsync(CancellationToken cancellationToken)
    {
        await RefreshAsync(cancellationToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(cancellationToken))
            await RefreshAsync(cancellationToken);
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            string userSid = WindowsIdentity.GetCurrent().User?.Value
                ?? throw new InvalidOperationException("Não foi possível identificar o usuário atual.");
            var snapshot = await Task.Run(() => reader.Read(userSid), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ApplySnapshot(snapshot);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            SetUnavailable("Não foi possível consultar os dados do armazenamento FGuard.",
                "Falha na leitura. Os totais e o histórico não estão disponíveis.");
        }
    }

    private void ApplySnapshot(OverviewSnapshot snapshot)
    {
        if (!snapshot.StoreAvailable)
        {
            SetUnavailable("O armazenamento local ainda não está inicializado.",
                "Regras, histórico e modo indisponíveis.");
            ServiceStatusText = "Indisponível";
            ServiceDetailText = "Armazenamento FGuard não encontrado.";
            return;
        }

        OverviewNotice = "Dados de regras e atividade lidos do armazenamento FGuard.";
        Rules.Clear();
        foreach (var rule in snapshot.Rules.OrderBy(rule => rule.AppName, StringComparer.CurrentCultureIgnoreCase))
            Rules.Add(ToRuleRow(rule));
        HasRules = Rules.Count > 0;
        RulesEmptyMessage = "Nenhuma regra persistida para este usuário.";

        int enabledCount = snapshot.Rules.Count(rule => rule.Enabled);
        int scheduledCount = snapshot.Rules.Count(rule => RuleEvaluator.IsActive(rule, DateTime.Now));
        RulesCountText = snapshot.Rules.Count.ToString("00", CultureInfo.InvariantCulture);
        EnabledCountText = $"{enabledCount} habilitada(s)";
        ScheduledCountText = scheduledCount.ToString("00", CultureInfo.InvariantCulture);
        ScheduledDetailText = "Agendas correspondentes ao horário local atual";

        (ModeText, ModeDetailText) = FormatMode(snapshot.ConfiguredMode);
        ApplyHeartbeat(snapshot.Heartbeat);
        if (snapshot.Emergency)
        {
            ServiceDetailText = "Trava de emergência registrada. A política efetiva não é inferida aqui.";
            ServiceStateKind = "Attention";
        }

        WorkerStatusText = string.IsNullOrWhiteSpace(snapshot.WorkerStatus)
            ? "Nenhum status reportado pelo serviço."
            : snapshot.WorkerStatus;
        WorkerStatusNote = snapshot.Emergency
            ? "Trava de emergência registrada. Confirme o resultado pela ferramenta Recovery."
            : "Status reportado pelo Worker. Não confirma, por si só, a política efetiva.";

        Events.Clear();
        foreach (string item in snapshot.RecentHistory.Take(5))
            Events.Add(ToRecentEvent(item));
        HasRecentEvents = Events.Count > 0;
        ActivityEmptyMessage = "Nenhum registro de atividade foi encontrado.";
    }

    private void ApplyHeartbeat(string? heartbeat)
    {
        if (!DateTimeOffset.TryParse(heartbeat, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var timestamp))
        {
            ServiceStatusText = "Sem confirmação";
            ServiceDetailText = "Nenhum heartbeat válido foi registrado.";
            ServiceStateKind = "Unavailable";
            return;
        }

        var age = DateTimeOffset.Now - timestamp;
        if (age >= TimeSpan.Zero && age < HeartbeatFreshness)
        {
            ServiceStatusText = "Heartbeat recente";
            ServiceDetailText = $"Última comunicação às {timestamp.ToLocalTime():HH:mm:ss}.";
            ServiceStateKind = "Active";
        }
        else
        {
            ServiceStatusText = "Heartbeat antigo";
            ServiceDetailText = $"Último heartbeat às {timestamp.ToLocalTime():HH:mm:ss}.";
            ServiceStateKind = "Attention";
        }
    }

    private void SetUnavailable(string notice, string detail)
    {
        OverviewNotice = notice;
        Rules.Clear();
        Events.Clear();
        HasRules = false;
        RulesEmptyMessage = detail;
        HasRecentEvents = false;
        ActivityEmptyMessage = "Histórico indisponível até que os dados possam ser lidos.";
        RulesCountText = "—";
        EnabledCountText = detail;
        ScheduledCountText = "—";
        ScheduledDetailText = detail;
        ModeText = "Não informado";
        ModeDetailText = detail;
        WorkerStatusText = "Status indisponível.";
        WorkerStatusNote = detail;
        ServiceStatusText = "Estado indisponível";
        ServiceDetailText = detail;
        ServiceStateKind = "Unavailable";
    }

    private static (string Mode, string Detail) FormatMode(string? mode) => mode?.ToLowerInvariant() switch
    {
        "simulation" => ("Simulação", "Modo configurado no armazenamento."),
        "audit" => ("Auditoria", "Modo configurado no armazenamento."),
        "block" => ("Bloqueio", "Modo configurado no armazenamento."),
        null or "" => ("Não informado", "Nenhum modo persistido."),
        _ => ("Desconhecido", "Valor de modo não reconhecido no armazenamento.")
    };

    private static RuleRow ToRuleRow(BlockRule rule)
    {
        string target = string.IsNullOrWhiteSpace(rule.ExecutablePath)
            ? "Caminho não informado"
            : rule.ExecutablePath;
        string schedule = rule.Days.Count == 0
            ? "Sem dias definidos"
            : $"{string.Join(", ", rule.Days.Distinct().OrderBy(day => (int)day).Select(FormatDay))} · {rule.StartTime:HH:mm}–{rule.EndTime:HH:mm}";
        return new RuleRow(
            string.IsNullOrWhiteSpace(rule.AppName) ? Path.GetFileName(target) : rule.AppName,
            target,
            schedule,
            "Este usuário",
            rule.Enabled ? "Habilitada" : "Desabilitada");
    }

    private static string FormatDay(DayOfWeek day) => CultureInfo.GetCultureInfo("pt-BR").DateTimeFormat.GetAbbreviatedDayName(day);

    private static RecentEvent ToRecentEvent(string item)
    {
        string time = "";
        string message = item;
        if (item.Length >= 16 && DateTime.TryParseExact(item[..14], "dd/MM HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            time = item[..14];
            message = item[16..];
        }

        string title;
        string markerKind;
        if (message.StartsWith("[Tentativa]", StringComparison.Ordinal))
            (title, markerKind) = ("Tentativa registrada", "Attempt");
        else if (message.StartsWith("[Auditoria]", StringComparison.Ordinal))
            (title, markerKind) = ("Evento de auditoria", "Audit");
        else if (message.StartsWith("[Prevista]", StringComparison.Ordinal))
            (title, markerKind) = ("Janela prevista", "Prediction");
        else
            (title, markerKind) = ("Registro", "Other");

        return new RecentEvent(title, message, time, markerKind);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
}

public sealed record RuleRow(string Name, string Target, string Schedule, string Scope, string State);

public sealed record RecentEvent(string Title, string Description, string Time, string MarkerKind);

internal sealed class RelayCommand(Action<object?> execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute(parameter);
}
