using System.Text.Json;
using FGuard.Core.Models;

namespace FGuard.Data.Repositories;

public sealed class RuleRepository
{
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FGuard");
    private readonly string path;
    private readonly bool readOnly;

    public RuleRepository(string? directory = null, bool readOnly = false)
    {
        if (directory is null && !Directory.Exists(DataDirectory))
            throw new DirectoryNotFoundException("Inicialize o armazenamento protegido com Setup/Initialize-Storage.ps1.");
        directory ??= DataDirectory;
        if (readOnly && !Directory.Exists(directory))
            throw new DirectoryNotFoundException("O armazenamento FGuard não está disponível para leitura.");
        if (!readOnly) Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "fguard.db");
        this.readOnly = readOnly;
        if (!readOnly)
        {
            using var db = OpenConnection();
            db.Query("PRAGMA journal_mode=WAL");
            db.Query("CREATE TABLE IF NOT EXISTS rules (id TEXT PRIMARY KEY, json TEXT NOT NULL)");
            db.Query("CREATE TABLE IF NOT EXISTS history (id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, message TEXT NOT NULL)");
            db.Query("CREATE TABLE IF NOT EXISTS seen_events (key TEXT PRIMARY KEY)");
            db.Query("CREATE TABLE IF NOT EXISTS state (key TEXT PRIMARY KEY, value TEXT NOT NULL)");
        }
    }

    private SqliteConnection OpenConnection() => new(path, readOnly);

    private void EnsureWritable()
    {
        if (readOnly) throw new InvalidOperationException("Este acesso ao armazenamento é somente para leitura.");
    }

    public List<BlockRule> GetAll()
    {
        using var db = OpenConnection();
        return db.Query("SELECT json FROM rules ORDER BY id")
            .Select(r => JsonSerializer.Deserialize<BlockRule>(r[0])!)
            .ToList();
    }

    public void Save(BlockRule rule)
    {
        EnsureWritable();
        using var db = OpenConnection();
        LegacyWrite(db, () => db.Query("INSERT INTO rules(id,json) VALUES(?1,?2) ON CONFLICT(id) DO UPDATE SET json=excluded.json",
            rule.Id, JsonSerializer.Serialize(rule)));
    }

    public void Delete(string id)
    {
        EnsureWritable();
        using var db = OpenConnection();
        LegacyWrite(db, () => db.Query("DELETE FROM rules WHERE id=?1", id));
    }

    private static void LegacyWrite(SqliteConnection db, Action write)
    {
        db.Query("BEGIN IMMEDIATE");
        try
        {
            if (db.Query("SELECT name FROM sqlite_master WHERE type='table' AND name='fg_schema'").Count != 0)
                throw new InvalidOperationException("Escrita legada desativada após migração.");
            write();
            db.Query("COMMIT");
        }
        catch { try { db.Query("ROLLBACK"); } catch (InvalidOperationException) { } throw; }
    }

    public void Log(string message)
    {
        EnsureWritable();
        using var db = OpenConnection();
        db.Query("INSERT INTO history(at,message) VALUES(?1,?2)", DateTimeOffset.Now.ToString("O"), message);
    }

    public List<string> History()
    {
        using var db = OpenConnection();
        return db.Query("SELECT at,message FROM history ORDER BY id DESC LIMIT 100")
            .Select(r => $"{DateTimeOffset.Parse(r[0]):dd/MM HH:mm:ss}  {r[1]}").ToList();
    }

    public (string Id, string Message)? LatestAttempt()
    {
        using var db = OpenConnection();
        var row = db.Query("SELECT id,message FROM history WHERE message LIKE '[Tentativa]%' ORDER BY id DESC LIMIT 1").FirstOrDefault();
        return row is null ? null : (row[0], row[1]);
    }

    public void RecordEvent(string key, string message)
    {
        EnsureWritable();
        using var db = OpenConnection();
        db.Query("BEGIN IMMEDIATE");
        try
        {
            if (db.Query("SELECT key FROM seen_events WHERE key=?1", key).Count == 0)
            {
                db.Query("INSERT INTO seen_events(key) VALUES(?1)", key);
                db.Query("INSERT INTO history(at,message) VALUES(?1,?2)", DateTimeOffset.Now.ToString("O"), message);
            }
            db.Query("COMMIT");
        }
        catch { db.Query("ROLLBACK"); throw; }
    }

    public void SetState(string key, string value)
    {
        EnsureWritable();
        using var db = OpenConnection();
        db.Query("INSERT INTO state(key,value) VALUES(?1,?2) ON CONFLICT(key) DO UPDATE SET value=excluded.value", key, value);
    }

    public string? GetState(string key)
    {
        using var db = OpenConnection();
        return db.Query("SELECT value FROM state WHERE key=?1", key).FirstOrDefault()?[0];
    }
}
