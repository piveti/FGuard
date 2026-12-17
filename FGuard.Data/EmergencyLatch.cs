using FGuard.Data.Repositories;

namespace FGuard.Data;

public static class EmergencyLatch
{
    private static string Location => Path.Combine(RuleRepository.DataDirectory, "emergency.flag");
    public static bool IsSet => File.Exists(Location);
    public static void Set() => File.WriteAllText(Location, DateTimeOffset.UtcNow.ToString("O"));
    public static void Clear() { if (File.Exists(Location)) File.Delete(Location); }
}
