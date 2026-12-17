using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Serialization;

namespace FGuard.App.Services;

public sealed record UpdateResult(string Status, Version? Version = null, Uri? ReleasePage = null);

public sealed class GitHubUpdateChecker
{
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    public async Task<UpdateResult> CheckAsync(CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://api.github.com/repos/piveti/FGuard/releases/latest");
            request.Headers.UserAgent.ParseAdd("FGuard-UpdateChecker");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Client.SendAsync(request, token);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new("Nenhuma versão publicada.");
            if (!response.IsSuccessStatusCode)
                return new("Não foi possível verificar atualizações.");

            var release = await response.Content.ReadFromJsonAsync<Release>(cancellationToken: token);
            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
            if (release is null || !Version.TryParse(release.Tag?.TrimStart('v', 'V'), out var latest))
                return new("Versão publicada em formato desconhecido.");
            static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
            if (Normalize(latest) <= Normalize(current)) return new("FGuard atualizado.");
            var page = Uri.TryCreate(release.Url, UriKind.Absolute, out var uri)
                && uri.Scheme == "https" && uri.Host == "github.com"
                && uri.AbsolutePath.StartsWith("/piveti/FGuard/releases/", StringComparison.OrdinalIgnoreCase)
                ? uri : null;
            return new($"Nova versão disponível: {latest}", latest, page);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return new("Verificação indisponível. Continuando inicialização.");
        }
    }

    private sealed record Release(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("html_url")] string? Url);
}
