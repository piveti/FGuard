namespace FGuard.Core.Services;

public static class TargetValidator
{
    public static string Validate(string raw, string windowsDirectory, string guardDirectory)
    {
        if (!Path.IsPathFullyQualified(raw) || raw.IndexOfAny(['*', '?', '%']) >= 0 || raw.StartsWith(@"\\"))
            throw new ArgumentException("Caminho inválido.");
        string path = Path.GetFullPath(raw);
        static bool Within(string path, string root) =>
            path.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        if (Within(path, windowsDirectory) || Within(path, guardDirectory) ||
            !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new ArgumentException("Executável protegido ou inválido.");
        for (FileSystemInfo? item = new FileInfo(path); item is not null;
             item = item is FileInfo file ? file.Directory : ((DirectoryInfo)item).Parent)
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Ponto de nova análise no caminho.");
        return path;
    }
}
