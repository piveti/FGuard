namespace FGuard.Core.Models;

public enum PolicyMode { Simulation, Audit, Block }

public static class SafetyState
{
    public static bool ShouldSynchronize(string? mode, string? emergency) =>
        emergency != "true" && Mode(mode) != PolicyMode.Simulation;

    public static PolicyMode Mode(string? value) => value switch
    {
        "Audit" => PolicyMode.Audit,
        "Block" => PolicyMode.Block,
        _ => PolicyMode.Simulation
    };
}
