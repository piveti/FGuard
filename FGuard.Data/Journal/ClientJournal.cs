using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using FGuard.Core.Contracts;
using FGuard.Data.Rules;
using FGuard.Data.Transport;

namespace FGuard.Data.Journal;

public sealed record ClientBinding(string ClientSid, string ServerSid, Guid ServiceInstanceId, string PipeName);
public enum JournalState { Prepared, Unknown, Confirmed }
public sealed record JournalEntry(ClientBinding Binding, Guid RequestId, string Fingerprint, byte[] Payload,
    JournalState State, RuleResultCode? Result, DateTimeOffset UpdatedAt);

// Per-user, DPAPI-protected journal. The directory DACL and current Windows identity
// are checked on every operation. No access to the operational database is involved.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class ClientJournal
{
    private readonly string directory;
    private readonly Func<byte[], bool, byte[]> protect;
    public ClientJournal(string? directory = null) : this(directory, UserProtection.Transform) { }
    internal ClientJournal(string? directory, Func<byte[], bool, byte[]> protect)
    {
        this.directory = Path.GetFullPath(directory ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FGuard", "RequestJournal"));
        this.protect = protect;
    }

    private static SecurityIdentifier User()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new UnauthorizedAccessException("Identidade indisponível.");
    }

    private FileStream Lock()
    {
        var sid = User();
        for (DirectoryInfo? p = new DirectoryInfo(directory); p is not null; p = p.Parent)
            if (p.Exists && (p.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Diretório do diário inseguro.");
        var security = new DirectorySecurity();
        security.SetOwner(sid);
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var dir = FileSystemAclExtensions.CreateDirectory(security, directory);
        var acl = FileSystemAclExtensions.GetAccessControl(dir, AccessControlSections.Owner | AccessControlSections.Access);
        if (!acl.AreAccessRulesProtected || !sid.Equals(acl.GetOwner(typeof(SecurityIdentifier))) ||
            acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Any(r => r.AccessControlType == AccessControlType.Allow && !sid.Equals(r.IdentityReference)))
            throw new UnauthorizedAccessException("ACL do diário incompatível.");
        string lockPath = Path.Combine(directory, "journal.lock");
        if (File.Exists(lockPath) && (File.GetAttributes(lockPath) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException();
        return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private string FilePath(Guid id) => Path.Combine(directory, id.ToString("N") + ".entry");
    private void CheckBinding(ClientBinding binding)
    {
        if (binding.ClientSid != User().Value || binding.ServiceInstanceId == Guid.Empty ||
            string.IsNullOrWhiteSpace(binding.ServerSid) || binding.PipeName != "FGuard.Rules.v1")
            throw new UnauthorizedAccessException("Contexto do diário incompatível.");
        _ = new SecurityIdentifier(binding.ServerSid);
    }

    private JournalEntry ReadFile(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).Length > 200000)
            throw new UnauthorizedAccessException("Entrada inválida.");
        byte[] plain = protect(File.ReadAllBytes(path), false);
        try { return JsonSerializer.Deserialize<JournalEntry>(plain) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private void WriteFile(JournalEntry entry)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(entry);
        byte[] encrypted;
        try { encrypted = protect(plain, true); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(encrypted); file.Flush(true); }
            File.Move(temp, FilePath(entry.RequestId), true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public JournalEntry Prepare(ClientBinding binding, RuleRequest request)
    {
        CheckBinding(binding);
        if (request.ServiceInstanceId != binding.ServiceInstanceId ||
            request is not (CreateRuleRequest or EditRuleRequest or DeleteRuleRequest or SetRuleEnabledRequest) ||
            RuleRequestValidation.Validate(request) is not null) throw new ArgumentException("Solicitação inválida.");
        using var gate = Lock();
        string path = FilePath(request.RequestId);
        string fingerprint = CommandFingerprint.Compute(request);
        if (File.Exists(path))
        {
            var existing = ReadFile(path);
            if (existing.Binding != binding || existing.Fingerprint != fingerprint) throw new InvalidOperationException("RequestId divergente.");
            return existing;
        }
        if (Directory.EnumerateFiles(directory, "*.entry").Take(257).Count() >= 256)
            throw new IOException("Diário cheio. Pendências exigem revisão.");
        var entry = new JournalEntry(binding, request.RequestId, fingerprint, PipeProtocol.Encode(request),
            JournalState.Prepared, null, DateTimeOffset.UtcNow);
        WriteFile(entry);
        return entry;
    }

    public JournalEntry Transition(ClientBinding binding, Guid id, JournalState state, RuleResultCode? result = null)
    {
        CheckBinding(binding);
        using var gate = Lock();
        var entry = ReadFile(FilePath(id));
        if (entry.Binding != binding) throw new UnauthorizedAccessException();
        if (entry.State == JournalState.Confirmed) return entry;
        if (state == JournalState.Prepared || state == JournalState.Confirmed &&
            (result is null or RuleResultCode.UnknownOutcome or RuleResultCode.Unauthorized))
            throw new ArgumentException("Transição inválida.");
        entry = entry with { State = state, Result = result, UpdatedAt = DateTimeOffset.UtcNow };
        WriteFile(entry);
        return entry;
    }

    public IReadOnlyList<JournalEntry> Entries(ClientBinding binding)
    {
        CheckBinding(binding);
        using var gate = Lock();
        var entries = new List<JournalEntry>();
        foreach (string file in Directory.EnumerateFiles(directory, "*.entry"))
        {
            var entry = ReadFile(file);
            if (entry.Binding != binding) continue;
            if (entry.State == JournalState.Confirmed && DateTimeOffset.UtcNow - entry.UpdatedAt > TimeSpan.FromDays(30))
                File.Delete(file);
            else entries.Add(entry);
        }
        return entries;
    }

    public static RuleRequest Decode(JournalEntry entry)
    {
        var request = PipeProtocol.Decode(entry.Payload);
        if (request.RequestId != entry.RequestId || request.ServiceInstanceId != entry.Binding.ServiceInstanceId ||
            request is not (CreateRuleRequest or EditRuleRequest or DeleteRuleRequest or SetRuleEnabledRequest) ||
            CommandFingerprint.Compute(request) != entry.Fingerprint) throw new InvalidDataException();
        return request;
    }
}
