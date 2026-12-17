using System.Globalization;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using FGuard.Core.Models;
using FGuard.Core.Services;
using FGuard.Data.Repositories;

namespace FGuard.App;

public partial class MainWindow : Window
{
    private async Task OpenRecoveryAsync(string? argument)
    {
        try
        {
            string exe = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory,
                "..", "Recovery", "FGuard.Recovery.exe"));
            string trustedRoot = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
                .TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
            if (!exe.StartsWith(trustedRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A recuperação administrativa deve estar instalada em Program Files.");
            if (!System.IO.File.Exists(exe))
                throw new System.IO.FileNotFoundException("Instale a ferramenta de recuperação na pasta protegida Recovery.", exe);
            var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
            if (argument is not null) start.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Falha ao iniciar recuperação.");
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
                MessageBox.Show("A operação falhou ou foi cancelada. Consulte a ferramenta de recuperação e a política local.", "FGuard");
            else
            {
                RefreshStatus();
                if (argument == "emergency")
                    MessageBox.Show("Emergência ativa. A remoção das regras locais FGuard foi verificada.", "FGuard");
            }
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "FGuard"); }
    }

    private async void Emergency_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Desativar os bloqueios FGuard e suspender a sincronização?", "FGuard",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            await OpenRecoveryAsync("emergency");
    }

    private async void Recovery_Click(object sender, RoutedEventArgs e) => await OpenRecoveryAsync(null);

    private RuleRepository? repository;
    private string? editingId;
    private bool loading;
    private readonly CheckBox[] days = new CheckBox[7];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private string? lastWarning;
    private bool warningInitialized;

    public MainWindow()
    {
        InitializeComponent();
        string[] names = ["Dom", "Seg", "Ter", "Qua", "Qui", "Sex", "Sáb"];
        for (int i = 0; i < 7; i++)
        {
            days[i] = new CheckBox { Content = names[i], Foreground = System.Windows.Media.Brushes.White,
                Margin = new Thickness(0, 0, 9, 5), IsChecked = i is >= 1 and <= 5 };
            DaysPanel.Children.Add(days[i]);
        }
        try
        {
            repository = new RuleRepository();
            Reload();
            timer.Tick += (_, _) => RefreshStatus();
            timer.Start();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Não foi possível abrir o banco. Consulte a configuração de permissões no LEIA-ME.";
            MessageBox.Show(ex.Message, "FGuard");
        }
        Closed += (_, _) => timer.Stop();
    }

    private void Reload()
    {
        if (repository is null) return;
        loading = true;
        RulesList.ItemsSource = repository.GetAll();
        loading = false;
        HistoryList.ItemsSource = repository.History();
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        if (repository is null) return;
        try
        {
            string sid = WindowsIdentity.GetCurrent().User!.Value;
            var active = repository.GetAll().Where(r => r.UserSid == sid && RuleEvaluator.IsActive(r, DateTime.Now)).ToList();
            string? heartbeat = repository.GetState("heartbeat");
            bool fresh = DateTimeOffset.TryParse(heartbeat, out var stamp) && DateTimeOffset.Now - stamp < TimeSpan.FromSeconds(60);
            string status = fresh ? repository.GetState("status") ?? "Serviço sem estado." : "Serviço sem sinal recente.";
            StatusText.Text = status + (active.Count == 0 ? "\nNenhuma regra ativa neste horário." :
                "\nHorários ativos: " + string.Join(" • ", active.Select(r => r.AppName + " — " + r.Message)));
            var attempt = repository.LatestAttempt();
            if (attempt is { } current && current.Id != lastWarning)
            {
                lastWarning = current.Id;
                if (warningInitialized)
                    MessageBox.Show(current.Message, "FGuard", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            warningInitialized = true;
            HistoryList.ItemsSource = repository.History();
        }
        catch (Exception ex) { StatusText.Text = "Falha ao atualizar: " + ex.Message; }
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        editingId = null;
        RulesList.SelectedItem = null;
        NameInput.Text = PathInput.Text = "";
        StartInput.Text = "08:00"; EndInput.Text = "18:00";
        MessageInput.Text = "Horário de foco.";
        EnabledInput.IsChecked = true;
        for (int i = 0; i < 7; i++) days[i].IsChecked = i is >= 1 and <= 5;
    }

    private void Rules_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || RulesList.SelectedItem is not BlockRule rule) return;
        editingId = rule.Id;
        NameInput.Text = rule.AppName; PathInput.Text = rule.ExecutablePath;
        StartInput.Text = rule.StartTime.ToString("HH:mm");
        EndInput.Text = rule.EndTime.ToString("HH:mm");
        MessageInput.Text = rule.Message; EnabledInput.IsChecked = rule.Enabled;
        for (int i = 0; i < 7; i++) days[i].IsChecked = rule.Days.Contains((DayOfWeek)i);
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Executáveis (*.exe)|*.exe" };
        if (dialog.ShowDialog() == true)
        {
            PathInput.Text = dialog.FileName;
            if (string.IsNullOrWhiteSpace(NameInput.Text))
                NameInput.Text = System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (repository is null) return;
        try
        {
            string path = TargetValidator.Validate(PathInput.Text.Trim(),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..")));
            if (string.IsNullOrWhiteSpace(NameInput.Text) || !System.IO.File.Exists(path)
                || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || path.IndexOfAny(['*', '?', '%']) >= 0)
                throw new ArgumentException("Informe um nome e um caminho válido de arquivo .exe.");
            if (!TimeOnly.TryParseExact(StartInput.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                || !TimeOnly.TryParseExact(EndInput.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)
                || start == end)
                throw new ArgumentException("Informe horários diferentes no formato HH:mm.");
            var selectedDays = Enumerable.Range(0, 7).Where(i => days[i].IsChecked == true).Select(i => (DayOfWeek)i).ToList();
            if (selectedDays.Count == 0) throw new ArgumentException("Selecione pelo menos um dia.");
            var rule = new BlockRule { Id = editingId ?? Guid.NewGuid().ToString(),
                UserSid = WindowsIdentity.GetCurrent().User!.Value, AppName = NameInput.Text.Trim(),
                ExecutablePath = path, StartTime = start, EndTime = end, Days = selectedDays,
                Message = MessageInput.Text.Trim(), Enabled = EnabledInput.IsChecked == true };
            repository.Save(rule);
            New_Click(sender, e);
            Reload();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Não foi possível salvar"); }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (repository is null || RulesList.SelectedItem is not BlockRule rule) return;
        if (MessageBox.Show("Excluir esta regra?", "FGuard", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        try { repository.Delete(rule.Id); New_Click(sender, e); Reload(); }
        catch (Exception ex) { MessageBox.Show(ex.Message); }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        try { Reload(); } catch (Exception ex) { MessageBox.Show(ex.Message); }
    }
}


