using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FGuard.Core.Contracts;

namespace FGuard.App;

public partial class RulesView : UserControl
{
    private RulesViewModel? Area => DataContext as RulesViewModel;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(15) };
    public RulesView()
    {
        InitializeComponent();
        clock.Tick += (_, _) => { if (Area is { } area) foreach (var row in area.Items) row.RefreshTime(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) clock.Start(); else clock.Stop(); };
        Unloaded += (_, _) => clock.Stop();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is RulesViewModel old) old.NewDraftRequested -= OpenNew;
            if (e.NewValue is RulesViewModel current) current.NewDraftRequested += OpenNew;
        };
    }
    private async void OpenNew() => await OpenEditor(null);
    private async Task OpenEditor(RuleListItem? item)
    {
        if (Area is not { } area) return;
        var dialog = new RuleEditorWindow(area, item) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true) await area.LoadAsync();
    }
    private void New_Click(object sender, RoutedEventArgs e) => OpenNew();
    private async void Edit_Click(object sender, RoutedEventArgs e)
    { if (Area?.Selected is { } item) await OpenEditor(item.Item); }
    private async void Search_Click(object sender, RoutedEventArgs e)
    { if (Area is { } area) await area.LoadAsync(); }
    private async void More_Click(object sender, RoutedEventArgs e)
    { if (Area is { } area) await area.LoadAsync(true); }
    private async void Resolve_Click(object sender, RoutedEventArgs e)
    { if (Area is { } area) await area.ResolveAsync(); }
    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (Area is not { CanRetry: true } area || area.PendingEntries.FirstOrDefault() is not { } entry) return;
        string state = entry.State == FGuard.Data.Journal.JournalState.Prepared ? "Não enviada" : "Resultado desconhecido";
        if (MessageBox.Show(Window.GetWindow(this), $"{state}. Consultar e, se seguro, reenviar {entry.RequestId}?",
            "Revisar solicitação", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            await area.RetryAsync(entry);
    }
    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Area is not { CanAct: true, Selected: { } row } area) return;
        if (MessageBox.Show(Window.GetWindow(this), "Excluir esta regra?", "Confirmar exclusão",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var result = await area.SubmitAsync(new DeleteRuleRequest(1, Guid.Empty, row.Item.Id, row.Item.Revision));
        if (result.Saved) await area.LoadAsync();
        MessageBox.Show(Window.GetWindow(this), result.Saved ? "Exclusão persistida. Remoção da política ainda não confirmada." : result.Message);
    }
    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (Area is not { CanAct: true, Selected: { } row } area) return;
        var result = await area.SubmitAsync(new SetRuleEnabledRequest(1, Guid.Empty, row.Item.Id,
            row.Item.Revision, !row.Item.Draft.Enabled));
        if (result.Saved) await area.LoadAsync();
        MessageBox.Show(Window.GetWindow(this), result.Message);
    }
}
