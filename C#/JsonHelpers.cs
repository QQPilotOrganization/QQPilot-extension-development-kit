using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace QQPilot.ExtensionKit;

/// <summary>与 QQPilot、OpenAI 往返时使用的 JSON 约定。</summary>
public static class QQPilotJson
{
    /// <summary>默认序列化选项：不转义中文、紧凑输出。</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static string Serialize(JsonNode? node) => node?.ToJsonString(Options) ?? "null";
}

/// <summary>容错读取 JSON 节点的小工具（QQPilot 的字段都是可缺省的）。</summary>
internal static class JsonHelpers
{
    /// <summary>节点是字符串时返回它，否则返回 null。</summary>
    public static string? AsString(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            return text;
        }
        return null;
    }

    /// <summary>非空白字符串才算数，用来实现 <c>pickString</c>。</summary>
    public static string? PickString(JsonNode? node)
    {
        var text = AsString(node);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>数字或数字字符串，用来实现 <c>pickNumber</c>。</summary>
    public static double? PickNumber(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<double>(out var number) && double.IsFinite(number))
        {
            return number;
        }

        if (value.TryGetValue<string>(out var text)
            && !string.IsNullOrWhiteSpace(text)
            && double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed))
        {
            return parsed;
        }

        return null;
    }

    /// <summary>
    /// 从 <c>"https://..."</c> 或 <c>{ "url": "https://..." }</c> 里取 URL。
    /// </summary>
    public static string? UrlOf(JsonNode? node)
    {
        var direct = AsString(node);
        if (direct is not null)
        {
            return direct.Length == 0 ? null : direct;
        }

        if (node is JsonObject obj)
        {
            var url = AsString(obj["url"]);
            if (!string.IsNullOrEmpty(url))
            {
                return url;
            }
        }

        return null;
    }
}
