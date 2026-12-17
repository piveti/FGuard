namespace FGuard.Core.Models;

public sealed class BlockRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string UserSid { get; set; } = "";
    public string ScheduleText => $"{StartTime.ToString("HH:mm")} - {EndTime.ToString("HH:mm")} | {(Enabled ? "Ativa" : "Desativada")}";
    public string AppName { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public List<DayOfWeek> Days { get; set; } = new();
    public string Message { get; set; } = "";
    public bool Enabled { get; set; } = true;
}
