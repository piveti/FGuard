using FGuard.Data.Repositories;
using System.Diagnostics;
using System.Text;

namespace FGuard.Data;

public static class PolicyCommand
{
    public static async Task<string> RunAsync(string script, string input, CancellationToken token, params string[] arguments)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-File", script }.Concat(arguments))
            start.ArgumentList.Add(arg);
        using var p = Process.Start(start) ?? throw new IOException("PowerShell indisponível.");
        try
        {
            var output = p.StandardOutput.ReadToEndAsync(ct);
            var error = p.StandardError.ReadToEndAsync(ct);
            await p.StandardInput.WriteAsync(input.AsMemory(), ct);
            p.StandardInput.Close();
            await p.WaitForExitAsync(ct);
            string stdout = await output, stderr = await error;
            if (p.ExitCode != 0) throw new IOException(stderr.Length > 0 ? stderr : "Falha no PowerShell.");
            return stdout;
        }
        finally { if (!p.HasExited) p.Kill(entireProcessTree: true); }
    }
}
