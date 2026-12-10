namespace QQPilot.ExtensionKit;

/// <summary>拼接上游地址。</summary>
public static class UrlHelper
{
    /// <summary>
    /// 拼接上游地址，并避免重复的 <c>/v1</c>、<c>/api</c> 前缀。
    /// <para>
    /// 兼容三种写法：<c>https://host</c>、<c>https://host/v1</c>、
    /// <c>https://host/v1/chat/completions</c>。
    /// </para>
    /// </summary>
    public static string JoinUrl(string baseUrl, string path)
    {
        var trimmed = baseUrl.TrimEnd('/');

        var queryIndex = path.IndexOf('?');
        var pathOnly = queryIndex >= 0 ? path[..queryIndex] : path;
        var query = queryIndex >= 0 ? path[(queryIndex + 1)..] : null;

        var suffix = pathOnly.StartsWith('/') ? pathOnly : "/" + pathOnly;

        if (trimmed.EndsWith("/chat/completions", StringComparison.Ordinal)
            && suffix.EndsWith("/chat/completions", StringComparison.Ordinal))
        {
            return query is null ? trimmed : $"{trimmed}?{query}";
        }

        foreach (var prefix in new[] { "/v1", "/api" })
        {
            if (trimmed.EndsWith(prefix, StringComparison.Ordinal)
                && suffix.StartsWith(prefix + "/", StringComparison.Ordinal))
            {
                suffix = suffix[prefix.Length..];
                break;
            }
        }

        return query is null ? $"{trimmed}{suffix}" : $"{trimmed}{suffix}?{query}";
    }
}
