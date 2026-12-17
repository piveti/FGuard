using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using FGuard.Core.Contracts;
using FGuard.Core.Services;

namespace FGuard.App;

public sealed class DayChoice(DayOfWeek day)
{
    public DayOfWeek Day => day;
    public string Label => CultureInfo.GetCultureInfo("pt-BR").DateTimeFormat.GetDayName(day);
    public bool Selected { get; set; }
}

public sealed class RuleEditorViewModel : INotifyPropertyChanged
{
    public string Name { get; set; }
    public string Path { get; set; }
    public string Start { get; set; }
    public string End { get; set; }
    public string Message { get; set; }
    public bool Enabled { get; set; }
    public IReadOnlyList<DayChoice> Days { get; }
    public string NameError { get; private set; } = "";
    public string PathError { get; private set; } = "";
    public string TimeError { get; private set; } = "";
    public string DaysError { get; private set; } = "";
    public string MessageError { get; private set; } = "";
    public string Feedback { get; set; } = "";
    private readonly string initial;
    private string Snapshot() => System.Text.Json.JsonSerializer.Serialize(new
        { Name, Path, Start, End, Message, Enabled, Days = Days.Where(d => d.Selected).Select(d => d.Day) });
    public bool Dirty => Snapshot() != initial;

    public RuleEditorViewModel(RuleDraft? draft)
    {
        Name = draft?.AppName ?? "";
        Path = draft?.ExecutablePath ?? "";
        Start = draft?.StartTime.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "08:00";
        End = draft?.EndTime.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "18:00";
        Message = draft?.Message ?? "";
        Enabled = draft?.Enabled ?? true;
        Days = Enum.GetValues<DayOfWeek>().Select(d => new DayChoice(d)
            { Selected = draft?.Days.Contains(d) ?? false }).ToArray();
        initial = Snapshot();
    }

    public RuleDraft? Validate()
    {
        NameError = string.IsNullOrWhiteSpace(Name) || Name.Length > 200 ? "Informe um nome de até 200 caracteres." : "";
        PathError = "";
        try
        {
            TargetValidator.Validate(Path, Environment.GetFolderPath(Environment.SpecialFolder.Windows), AppContext.BaseDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        { PathError = "Selecione um executável local válido fora das pastas protegidas."; }
        bool times = TimeOnly.TryParseExact(Start, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            && TimeOnly.TryParseExact(End, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        TimeOnly.TryParseExact(End, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end);
        TimeError = !times || start == end ? "Use horários HH:mm diferentes." : "";
        var days = Days.Where(d => d.Selected).Select(d => d.Day).ToArray();
        DaysError = days.Length == 0 ? "Selecione pelo menos um dia." : "";
        MessageError = Message.Length > 2000 ? "A mensagem deve ter até 2.000 caracteres." : "";
        foreach (string property in new[] { nameof(NameError), nameof(PathError), nameof(TimeError), nameof(DaysError), nameof(MessageError) })
            Changed(property);
        if (new[] { NameError, PathError, TimeError, DaysError, MessageError }.Any(s => s.Length > 0)) return null;
        var draft = new RuleDraft(Name.Trim(), Path, start, end, [.. days], Message, Enabled);
        return draft;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public void SetFeedback(string text) { Feedback = text; Changed(nameof(Feedback)); }
    private void Changed([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
}
