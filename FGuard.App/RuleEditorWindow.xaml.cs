using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using FGuard.Core.Contracts;
using Microsoft.Win32;

namespace FGuard.App;

public partial class RuleEditorWindow : Window
{
    private readonly RulesViewModel area;
    private readonly RuleListItem? original;
    private readonly Guid newId = Guid.NewGuid();
    private RuleEditorViewModel Editor => (RuleEditorViewModel)DataContext;
    private bool sending, saved;

    public RuleEditorWindow(RulesViewModel area, RuleListItem? original)
    {
        InitializeComponent();
        this.area = area;
        this.original = original;
        DataContext = new RuleEditorViewModel(original?.Draft);
        ApplyContrast();
        SystemParameters.StaticPropertyChanged += ContrastChanged;
        Closed += (_, _) => SystemParameters.StaticPropertyChanged -= ContrastChanged;
        SaveButton.IsEnabled = area.CanMutate;
        Availability.Text = area.CanMutate ? "Salvar confirma apenas a persistência." : area.MutationReason;
        Loaded += (_, _) => NameField.Focus();
    }

    private void ContrastChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) Dispatcher.Invoke(ApplyContrast);
    }

    private void ApplyContrast()
    {
        foreach (var key in new[] { "ApplicationBackgroundBrush", "TextPrimaryBrush", "TextSecondaryBrush", "AttentionBrush" })
            Resources.Remove(key);
        if (!SystemParameters.HighContrast) return;
        Resources["ApplicationBackgroundBrush"] = SystemColors.WindowBrush;
        Resources["TextPrimaryBrush"] = SystemColors.WindowTextBrush;
        Resources["TextSecondaryBrush"] = SystemColors.WindowTextBrush;
        Resources["AttentionBrush"] = SystemColors.WindowTextBrush;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Executáveis (*.exe)|*.exe", CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog(this) == true) PathField.Text = dialog.FileName;
    }

    private RuleDraft? ValidateDraft()
    {
        var draft = Editor.Validate();
        if (draft is not null) return draft;
        if (Editor.NameError.Length > 0) NameField.Focus();
        else if (Editor.PathError.Length > 0) PathField.Focus();
        else if (Editor.TimeError.Length > 0) StartField.Focus();
        else if (Editor.DaysError.Length > 0) FocusFirst(DaysField);
        return null;
    }

    private static bool FocusFirst(DependencyObject root)
    {
        if (root is System.Windows.Controls.CheckBox box) return box.Focus();
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FocusFirst(VisualTreeHelper.GetChild(root, i))) return true;
        return false;
    }

    private void Validate_Click(object sender, RoutedEventArgs e)
    {
        if (ValidateDraft() is not null) Editor.SetFeedback("Rascunho válido para revisão local. Nenhuma alteração foi enviada.");
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (sending || !area.CanMutate || ValidateDraft() is not { } draft) return;
        sending = true;
        SaveButton.IsEnabled = false;
        try
        {
            RuleRequest request = original is null
                ? new CreateRuleRequest(1, Guid.Empty, newId, draft)
                : new EditRuleRequest(1, Guid.Empty, original.Id, original.Revision, draft);
            var result = await area.SubmitAsync(request);
            Editor.SetFeedback(result.Message);
            if (result.Saved) { saved = true; DialogResult = true; }
        }
        finally { sending = false; SaveButton.IsEnabled = area.CanMutate; }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (sending && !saved) { e.Cancel = true; return; }
        if (!saved && Editor.Dirty && MessageBox.Show(this, "Descartar as alterações do rascunho?",
            "Descartar rascunho", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            e.Cancel = true;
    }
}
