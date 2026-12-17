using FGuard.Core.Models;

namespace FGuard.Core.Services;

public static class RuleEvaluator
{
    public static bool IsActive(BlockRule rule, DateTime now)
    {
        if (!rule.Enabled || rule.StartTime == rule.EndTime)
            return false;

        var time = TimeOnly.FromDateTime(now);
        var day = now.DayOfWeek;

        if (rule.StartTime < rule.EndTime)
            return rule.Days.Contains(day)
                && time >= rule.StartTime && time < rule.EndTime;

        if (time >= rule.StartTime)
            return rule.Days.Contains(day);

        if (time < rule.EndTime)
            return rule.Days.Contains((DayOfWeek)(((int)day + 6) % 7));

        return false;
    }
}
