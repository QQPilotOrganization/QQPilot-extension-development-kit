namespace QQPilot.ExtensionKit;

/// <summary>
/// 校验 QQPilot 发来的 Authorization。
/// <para>
/// QQPilot 配置里填的 API Key 会以 <c>Bearer &lt;token&gt;</c> 发出；这里也兼容不带
/// <c>Bearer </c> 前缀的裸 token。<c>token == ""</c> 表示不校验。
/// </para>
/// </summary>
public static class Authorization
{
    public static bool Authorize(string? authorizationHeader, string token)
    {
        if (token.Length == 0)
        {
            return true;
        }

        if (authorizationHeader is null)
        {
            return false;
        }

        var value = authorizationHeader.StartsWith("bearer ", StringComparison.OrdinalIgnoreCase)
            ? authorizationHeader["bearer ".Length..].Trim()
            : authorizationHeader.Trim();

        return string.Equals(value, token, StringComparison.Ordinal);
    }
}
