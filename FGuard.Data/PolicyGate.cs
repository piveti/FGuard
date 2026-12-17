using FGuard.Data.Repositories;

namespace FGuard.Data;

public static class PolicyGate
{
    public static async Task<FileStream> AcquireAsync(CancellationToken token)
    {
        string path = Path.Combine(RuleRepository.DataDirectory, "policy.lock");
        for (int i = 0; i < 100; i++)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (i < 99) { await Task.Delay(100, token); }
        }
        throw new IOException("Não foi possível obter a trava da política.");
    }
}
