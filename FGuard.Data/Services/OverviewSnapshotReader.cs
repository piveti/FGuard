using FGuard.Core.Models;
using FGuard.Data.Repositories;

namespace FGuard.Data.Services;

/// <summary>Reads the existing store for the overview without initializing a missing store.</summary>
public sealed class OverviewSnapshotReader(string? dataDirectory = null)
{
    private readonly string directory = dataDirectory ?? RuleRepository.DataDirectory;

    public OverviewSnapshot Read(string userSid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userSid);

        string databasePath = Path.Combine(directory, "fguard.db");
        if (!StoreFileExists(directory, databasePath))
            return OverviewSnapshot.Unavailable;

        var repository = new RuleRepository(directory, readOnly: true);
        var rules = repository.GetAll()
            .Where(rule => string.Equals(rule.UserSid, userSid, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var history = repository.History();
        bool emergency = File.Exists(Path.Combine(directory, "emergency.flag"))
            || string.Equals(repository.GetState("emergency"), "true", StringComparison.OrdinalIgnoreCase);

        return new OverviewSnapshot(
            StoreAvailable: true,
            Rules: rules,
            RecentHistory: history,
            Heartbeat: repository.GetState("heartbeat"),
            ConfiguredMode: repository.GetState("mode"),
            WorkerStatus: repository.GetState("status"),
            Emergency: emergency);
    }

    private static bool StoreFileExists(string directory, string databasePath)
    {
        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.Directory) == 0)
                return false;
            return (File.GetAttributes(databasePath) & FileAttributes.Directory) == 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}

public sealed record OverviewSnapshot(
    bool StoreAvailable,
    IReadOnlyList<BlockRule> Rules,
    IReadOnlyList<string> RecentHistory,
    string? Heartbeat,
    string? ConfiguredMode,
    string? WorkerStatus,
    bool Emergency)
{
    public static OverviewSnapshot Unavailable { get; } = new(
        StoreAvailable: false,
        Rules: Array.Empty<BlockRule>(),
        RecentHistory: Array.Empty<string>(),
        Heartbeat: null,
        ConfiguredMode: null,
        WorkerStatus: null,
        Emergency: false);
}
