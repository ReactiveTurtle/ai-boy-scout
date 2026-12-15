using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

public class GitLabAddress(Uri? server)
{
    public Uri? Server { get; } = server;
    public static Uri? NormalizeServer(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length > 2048 || !Uri.TryCreate(value.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) ||
            !(uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Нужен HTTPS URL сервера GitLab без credentials/query/fragment (HTTP допустим только для loopback).");
        return uri;
    }
    public (string Url, string Project, long Iid) Address(string? value)
    {
        var server = Server ?? throw new InvalidOperationException("Настройте подключение GitLab для проекта в диалоге плагина.");
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048 || !Uri.TryCreate(value, UriKind.Absolute, out var url) || url.UserInfo.Length != 0 || url.Query.Length != 0 ||
            url.Scheme != server.Scheme || !url.Authority.Equals(server.Authority, StringComparison.OrdinalIgnoreCase) ||
            !url.AbsolutePath.StartsWith(server.AbsolutePath, StringComparison.Ordinal))
            throw new ArgumentException("Нужен MR явно настроенного GitLab сервера, без credentials и query.");
        var path = url.AbsolutePath[server.AbsolutePath.Length..].TrimEnd('/');
        var match = Regex.Match(path, "^(.+)/-/merge_requests/([1-9][0-9]*)$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (!match.Success || !long.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var iid))
            throw new ArgumentException("Ожидается URL /group/project/-/merge_requests/<iid>.");
        var segments = match.Groups[1].Value.Split('/').Select(Uri.UnescapeDataString).ToArray();
        if (segments.Length < 2 || segments.Any(part => part is "" or "." or ".." || part.Any(ch => char.IsControl(ch) || "/\\?#%".Contains(ch))))
            throw new ArgumentException("Некорректный путь проекта GitLab.");
        return (new Uri(server, string.Join('/', segments.Select(Uri.EscapeDataString)) + "/-/merge_requests/" + iid).AbsoluteUri,
            string.Join('/', segments), iid);
    }
}
