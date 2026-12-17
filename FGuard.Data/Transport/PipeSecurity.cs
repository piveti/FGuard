using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using System.IO.Pipes;

namespace FGuard.Data.Transport;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class PipeSecurity
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Length; public IntPtr Descriptor; public bool Inherit; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string s, uint revision, out IntPtr descriptor, out uint size);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipe(string name, uint openMode, uint pipeMode, uint instances,
        uint outSize, uint inSize, uint timeout, ref SecurityAttributes attributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafePipeHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    internal const uint ClientAccess = 0x12019b;
    internal static string ValidateSid(string sid) => new SecurityIdentifier(sid).Value;
    internal static string ValidateName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 100 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '.')
            ? name : throw new ArgumentException("Nome de pipe inválido.");

    internal static NamedPipeServerStream Create(string name, string serverSid, string clientSid)
    {
        string sddl = $"D:P(A;;GA;;;SY)(A;;GA;;;{ValidateSid(serverSid)})(A;;0x12019b;;;{ValidateSid(clientSid)})";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out var descriptor, out _))
            throw new Win32Exception();
        try
        {
            var sa = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            // Overlapped, first instance, duplex. Reject remote clients.
            var handle = CreateNamedPipe(@"\\.\pipe\" + ValidateName(name), 0x40080003, 8, 1, 65536, 65536, 0, ref sa);
            if (handle.IsInvalid) { handle.Dispose(); throw new Win32Exception(); }
            return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle);
        }
        finally { LocalFree(descriptor); }
    }

    internal static void VerifyServer(SafePipeHandle pipe, string expectedSid)
    {
        expectedSid = ValidateSid(expectedSid);
        if (!GetNamedPipeServerProcessId(pipe, out uint pid)) throw new Win32Exception();
        using var process = OpenProcess(0x101000, false, pid); // query limited + synchronize
        if (process.IsInvalid || !OpenProcessToken(process, 8, out var token)) throw new UnauthorizedAccessException("Token do servidor indisponível.");
        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
        {
            if (identity.User?.Value != expectedSid || !GetNamedPipeServerProcessId(pipe, out uint again)
                || again != pid || WaitForSingleObject(process, 0) != 258)
                throw new UnauthorizedAccessException("Identidade do servidor inválida.");
        }
    }
}
