using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace QQPilot.ExtensionKit;

/// <summary>
/// 读取配置文件（默认 <c>config.json</c>），并套用环境变量。
/// <para>
/// 环境变量优先级最高：<c>QQPILOT_CONFIG</c> / <c>QQPILOT_HOST</c> / <c>QQPILOT_PORT</c> /
/// <c>QQPILOT_TOKEN</c> / <c>QQPILOT_UPSTREAM</c> / <c>QQPILOT_API_KEY</c>。
/// </para>
/// </summary>
public static class ConfigLoader
{
    public static QQPilotConfig Load(string? path = null)
    {
        var configPath = path
            ?? Environment.GetEnvironmentVariable("QQPILOT_CONFIG")
            ?? "config.json";

        var raw = ReadConfigFile(configPath);
        var upstreamRaw = raw["upstream"] as JsonObject ?? new JsonObject();
        var defaults = new QQPilotConfig();

        var port = PickNumber(Environment.GetEnvironmentVariable("QQPILOT_PORT"))
            ?? PickNumber(raw["port"])
            ?? PickNumber(raw["post"]);

        var timeout = PickNumber(upstreamRaw["timeoutSeconds"])
            ?? PickNumber(upstreamRaw["timeout"]);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (upstreamRaw["headers"] is JsonObject headerObject)
        {
            foreach (var (name, value) in headerObject)
            {
                headers[name] = HeaderValue(value);
            }
        }

        return new QQPilotConfig
        {
            Host = PickString(Environment.GetEnvironmentVariable("QQPILOT_HOST"))
                ?? PickString(raw["host"])
                ?? defaults.Host,
            Port = port is null ? defaults.Port : (int)Math.Round(port.Value),
            Token = PickString(Environment.GetEnvironmentVariable("QQPILOT_TOKEN"))
                ?? PickString(raw["token"])
                ?? defaults.Token,
            Upstream = new UpstreamConfig
            {
                Server = PickString(Environment.GetEnvironmentVariable("QQPILOT_UPSTREAM"))
                    ?? PickString(upstreamRaw["server"])
                    ?? defaults.Upstream.Server,
                ApiKey = PickString(Environment.GetEnvironmentVariable("QQPILOT_API_KEY"))
                    ?? PickString(upstreamRaw["apiKey"])
                    ?? PickString(upstreamRaw["api_key"])
                    ?? defaults.Upstream.ApiKey,
                Model = PickString(upstreamRaw["model"]) ?? defaults.Upstream.Model,
                TimeoutSeconds = timeout is null ? defaults.Upstream.TimeoutSeconds : (int)Math.Round(timeout.Value),
                Headers = headers,
            },
        };
    }

    private static JsonObject ReadConfigFile(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path).Trim();
        }
        catch (FileNotFoundException)
        {
            Console.Error.WriteLine($"[qqpilot] 没有找到配置文件 {path}，使用默认配置。");
            return new JsonObject();
        }
        catch (DirectoryNotFoundException)
        {
            Console.Error.WriteLine($"[qqpilot] 没有找到配置文件 {path}，使用默认配置。");
            return new JsonObject();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"读取配置文件 {path} 失败: {error.Message}", error);
        }

        if (text.Length == 0)
        {
            return new JsonObject();
        }

        try
        {
            return JsonNode.Parse(text) as JsonObject ?? new JsonObject();
        }
        catch (JsonException error)
        {
            throw new InvalidOperationException($"配置文件 {path} 不是合法 JSON: {error.Message}", error);
        }
    }

    private static string? PickString(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string? PickString(JsonNode? value)
    {
        return JsonHelpers.PickString(value);
    }

    private static double? PickNumber(JsonNode? value) => JsonHelpers.PickNumber(value);

    private static double? PickNumber(string? value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
            ? parsed
            : null;
    }

    private static string HeaderValue(JsonNode? value)
    {
        if (value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text))
        {
            return text;
        }
        return value?.ToJsonString() ?? "";
    }
}
