using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using FGuard.Data.Reconciliation;
using FGuard.Data.Repositories;
using FGuard.Data.Rules;
using FGuard.Core.Contracts;
using Microsoft.Win32;

namespace FGuard.Setup;

internal static class Program
{
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FGuard");
    private static readonly string Store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FGuard");
    private static readonly string Menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "FGuard.lnk");
    private static readonly string Manifest = Path.Combine(Root, "installation.json");
    private static readonly string Installer = Path.Combine(Root, "FGuard-Setup.exe");
    private static readonly string Worker = Path.Combine(Root, "Worker", "FGuard.Worker.exe");
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\FGuard";
    private sealed record FileEntry(string Path, string Sha256);
    private sealed record Installation(bool ServiceRegistered, FileEntry[] Files);
    private sealed class NoIdentity : IRequestIdentityProvider { public string? GetAuthenticatedSid() => null; }

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        bool uninstall = args.Length == 1 && args[0] == "--uninstall";
        if (args.Length != 0 && !uninstall) return;
        Application.Run(new Wizard(uninstall));
    }

    private sealed class Wizard : Form
    {
        private readonly bool uninstall;
        private readonly CheckBox service = new() { Text = "Registrar o serviço Windows (inicialização manual)", Checked = true, AutoSize = true };
        private readonly Button action = new() { Text = "Instalar", Width = 110, Height = 34 };
        private readonly Button cancel = new() { Text = "Fechar", Width = 100, Height = 34 };
        private readonly Label status = new() { AutoSize = false, Width = 485, Height = 72 };

        public Wizard(bool uninstall)
        {
            this.uninstall = uninstall;
            Text = uninstall ? "Desinstalação do FGuard" : "Instalação do FGuard";
            Width = 550; Height = 330; StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false;
            BackColor = System.Drawing.Color.FromArgb(23, 23, 29);
            ForeColor = System.Drawing.Color.FromArgb(242, 240, 245);
            Font = new System.Drawing.Font("Segoe UI", 10);
            var title = new Label { Text = uninstall ? "Desinstalar FGuard" : "FGuard · Instalação de laboratório",
                Font = new System.Drawing.Font("Segoe UI", 17, System.Drawing.FontStyle.Bold), AutoSize = true, Left = 20, Top = 18 };
            Controls.Add(title);
            var description = new Label { Left = 22, Top = 61, Width = 490, Height = 54, Text =
                uninstall ? "Os dados em ProgramData serão preservados. Feche o FGuard antes de continuar."
                : "Instala a interface, o Worker e o Recovery. As políticas e mutações permanecem desativadas." };
            Controls.Add(description);
            service.Left = 22; service.Top = 116; service.Visible = !uninstall; Controls.Add(service);
            status.Left = 22; status.Top = 146;
            status.Text = uninstall ? "A desinstalação preserva o banco e o diário." :
                "Destino · " + Root + "\nO canal autenticado exige configuração de identidade dedicada.";
            Controls.Add(status);
            action.Text = uninstall ? "Desinstalar" : "Instalar";
            action.Left = 290; action.Top = 235; cancel.Left = 408; cancel.Top = 235;
            Controls.Add(action); Controls.Add(cancel);
            cancel.Click += (_, _) => Close();
            action.Click += async (_, _) =>
            {
                action.Enabled = cancel.Enabled = service.Enabled = false;
                status.Text = "Aguarde…";
                try
                {
                    bool register = service.Checked;
                    await Task.Run(() => { if (this.uninstall) Remove(); else Install(register); });
                    status.Text = uninstall ? "Desinstalação concluída. A remoção do instalador pode exigir reinício." :
                        "Instalação concluída. O serviço, quando registrado, permanece parado.";
                    action.Visible = false;
                }
                catch (Exception ex)
                {
                    status.Text = "Operação interrompida. Verifique a mensagem.";
                    MessageBox.Show(this, ex.Message, "FGuard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    action.Visible = false;
                }
                finally { cancel.Enabled = true; }
            };
            AcceptButton = action; CancelButton = cancel;
        }
    }

    private static void InitializeFreshStore()
    {
        if (Directory.Exists(Store) || File.Exists(Store))
            throw new IOException("O armazenamento FGuard já existe. Preserve-o e revise a compatibilidade antes de instalar.");
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var acl = new DirectorySecurity();
        acl.SetOwner(admins);
        acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { admins, system })
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        FileSystemAclExtensions.CreateDirectory(acl, Store);
        var actual = FileSystemAclExtensions.GetAccessControl(new DirectoryInfo(Store));
        if (!actual.AreAccessRulesProtected || !admins.Equals(actual.GetOwner(typeof(SecurityIdentifier))))
            throw new UnauthorizedAccessException("Armazenamento não foi criado com a ACL esperada.");
        _ = new RuleRepository(Store);
        string db = Path.Combine(Store, "fguard.db");
        new RuleCommandStore(db, new NoIdentity()).Migrate();
        new ReconcileStore(db).Migrate();
    }

    private static string SafePath(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) throw new InvalidDataException();
        string result = Path.GetFullPath(Path.Combine(Root, relative));
        if (!result.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Caminho fora da instalação.");
        return result;
    }

    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static void Install(bool register)
    {
        if (Directory.Exists(Root) || File.Exists(Root) || Directory.Exists(Store) || File.Exists(Store))
            throw new IOException("Instalação ou armazenamento já existente. Faça backup e revise antes de prosseguir.");
        if (NativeService.Exists()) throw new IOException("O serviço FGuard já existe.");
        using var payload = typeof(Program).Assembly.GetManifestResourceStream("FGuard.Setup.Payload.zip")
            ?? throw new InvalidOperationException("Pacote de instalação ausente.");
        using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
        var entries = zip.Entries.Where(e => !e.FullName.EndsWith('/')).ToArray();
        foreach (var entry in entries) _ = SafePath(entry.FullName.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Root);
        foreach (var entry in entries)
        {
            string path = SafePath(entry.FullName.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
        if (!File.Exists(SafePath(@"App\FGuard.App.exe")) || !File.Exists(Worker) ||
            !File.Exists(SafePath(@"Recovery\FGuard.Recovery.exe")) ||
            !File.Exists(SafePath(@"Worker\Reconcile.ps1")) || !File.Exists(SafePath(@"Recovery\Reconcile.ps1")))
            throw new InvalidDataException("Pacote incompleto.");
        File.Copy(Environment.ProcessPath ?? throw new IOException(), Installer, false);
        var files = Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .Select(p => new FileEntry(Path.GetRelativePath(Root, p), Hash(p))).ToArray();
        File.WriteAllText(Manifest, JsonSerializer.Serialize(new Installation(register, files)));
        using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
            .CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "FGuard");
            key.SetValue("DisplayVersion", "0.1.0");
            key.SetValue("InstallLocation", Root);
            key.SetValue("UninstallString", "\"" + Installer + "\" --uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        CreateShortcut();
        InitializeFreshStore();
        if (register) NativeService.Create(Worker);
    }

    private static void CreateShortcut()
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("Atalhos indisponíveis.");
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic link = shell.CreateShortcut(Menu);
        link.TargetPath = SafePath(@"App\FGuard.App.exe");
        link.WorkingDirectory = SafePath("App");
        link.Save();
        Marshal.FinalReleaseComObject(link);
        Marshal.FinalReleaseComObject(shell);
    }

    private static void Remove()
    {
        if (!File.Exists(Manifest)) throw new IOException("Manifesto de instalação ausente.");
        var install = JsonSerializer.Deserialize<Installation>(File.ReadAllText(Manifest)) ?? throw new InvalidDataException();
        // Validate every path before changing anything. Never remove user data.
        foreach (var entry in install.Files) _ = SafePath(entry.Path);
        if (NativeService.Exists())
        {
            if (!install.ServiceRegistered) throw new IOException("Serviço existente não pertence a esta instalação.");
            NativeService.StopAndDelete(Worker);
        }
        var skipped = new List<string>();
        foreach (var entry in install.Files.Where(e => !string.Equals(SafePath(e.Path), Installer, StringComparison.OrdinalIgnoreCase)))
        {
            string path = SafePath(entry.Path);
            if (!File.Exists(path)) continue;
            if (Hash(path) != entry.Sha256) { skipped.Add(entry.Path); continue; }
            try { File.Delete(path); } catch (IOException) { skipped.Add(entry.Path); }
        }
        if (skipped.Count > 0)
            throw new IOException("Arquivos alterados ou em uso foram preservados. Feche o FGuard e revise: " + string.Join(", ", skipped.Take(5)));
        if (File.Exists(Menu)) File.Delete(Menu);
        RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).DeleteSubKeyTree(UninstallKey, false);
        File.Delete(Manifest);
        foreach (string dir in Directory.EnumerateDirectories(Root, "*", SearchOption.AllDirectories)
            .OrderByDescending(p => p.Length))
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        if (!MoveFileEx(Installer, null, 4)) throw new IOException("Não foi possível agendar a remoção do instalador.");
        // The running executable can only be removed after restart.
        MoveFileEx(Root, null, 4);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string? next, int flags);
}
