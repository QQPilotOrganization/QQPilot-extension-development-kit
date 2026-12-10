using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace QQPilot.ExtensionKit;

/// <summary>回复协议：解析上游响应、构造 QQPilot 能直接使用的响应。</summary>
public static class ReplyBuilder
{
    private const string AttachmentSeparator = "[[NEXT]]";

    /// <summary>
    /// 从 <c>images</c> / <c>audios</c> / <c>files</c> 里取出 URL 列表。
    /// <para>
    /// 兼容 <c>{ "image_url": { "url": "..." } }</c>、<c>{ "url": "..." }</c>、
    /// 纯字符串以及 <c>{ "b64_json": "..." }</c> 几种写法。
    /// </para>
    /// </summary>
    public static List<string> CollectAttachmentUrls(JsonNode? value)
    {
        var urls = new List<string>();
        if (value is not JsonArray items)
        {
            return urls;
        }

        foreach (var item in items)
        {
            if (item is JsonValue itemValue && itemValue.TryGetValue<string>(out var text))
            {
                if (text.Length > 0)
                {
                    urls.Add(text);
                }
                continue;
            }

            if (item is not JsonObject record)
            {
                continue;
            }

            var direct = JsonHelpers.UrlOf(record["url"]);
            if (direct is not null)
            {
                urls.Add(direct);
                continue;
            }

            var found = false;
            foreach (var key in new[] { "image_url", "audio_url", "file_url", "video_url" })
            {
                var url = JsonHelpers.UrlOf(record[key]);
                if (url is not null)
                {
                    urls.Add(url);
                    found = true;
                    break;
                }
            }

            if (found)
            {
                continue;
            }

            var base64 = JsonHelpers.AsString(record["b64_json"]);
            if (!string.IsNullOrEmpty(base64))
            {
                urls.Add($"data:application/octet-stream;base64,{base64}");
            }
        }

        return urls;
    }

    /// <summary>
    /// 解析上游返回的响应，这是扩展的「输出接口」。
    /// <para>
    /// 不管上游是 OpenAI 原生响应，还是 QQPilot 扩展过的
    /// <c>images</c> / <c>audios</c> / <c>files</c>，都会被整理成统一的
    /// <see cref="ReplyMessage"/>。
    /// </para>
    /// </summary>
    public static ReplyMessage GetReplyMessage(JsonNode? response)
    {
        var root = response as JsonObject;
        var choice = root?["choices"] is JsonArray choices && choices.Count > 0
            ? choices[0] as JsonObject
            : null;
        var message = choice?["message"] as JsonObject;

        return new ReplyMessage
        {
            Content = JsonHelpers.AsString(message?["content"]) ?? "",
            Reasoning = JsonHelpers.AsString(message?["reasoning_content"]) ?? "",
            Images = CollectAttachmentUrls(message?["images"]),
            Audios = CollectAttachmentUrls(message?["audios"]),
            Files = CollectAttachmentUrls(message?["files"]),
            FinishReason = JsonHelpers.AsString(choice?["finish_reason"]) ?? "",
            Raw = root,
        };
    }

    /// <summary>
    /// 构造一条 QQPilot 能直接使用的 Chat Completion 响应。
    /// <para>
    /// 例：把上游的纯文本换成语音，或额外附加图片：
    /// <c>BuildChatCompletionResponse("", new ReplyOptions { Audios = new[] { dataUrl } })</c>。
    /// </para>
    /// </summary>
    public static JsonObject BuildChatCompletionResponse(string content, ReplyOptions? options = null)
    {
        options ??= new ReplyOptions();

        var message = new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = content,
        };

        if (!string.IsNullOrEmpty(options.Reasoning))
        {
            message["reasoning_content"] = options.Reasoning;
        }

        AddAttachments(message, "images", "image_url", options.Images);
        AddAttachments(message, "audios", "audio_url", options.Audios);
        AddAttachments(message, "files", "file_url", options.Files);

        var response = new JsonObject
        {
            ["id"] = $"chatcmpl-{ToBase36(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())}",
            ["object"] = "chat.completion",
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["model"] = options.Model ?? "qqpilot-extension",
            ["choices"] = new JsonArray
            {
                new JsonObject
                {
                    ["index"] = 0,
                    ["message"] = message,
                    ["finish_reason"] = options.FinishReason ?? "stop",
                },
            },
            ["usage"] = options.Usage?.DeepClone() ?? new JsonObject
            {
                ["prompt_tokens"] = 0,
                ["completion_tokens"] = 0,
                ["total_tokens"] = 0,
            },
        };

        if (options.Extra is not null)
        {
            foreach (var (key, value) in options.Extra)
            {
                response[key] = value?.DeepClone();
            }
        }

        return response;
    }

    /// <summary>
    /// 按 QQPilot 的 <c>[[NEXT]]</c> 约定拆分回复。
    /// <para>QQPilot 会把包含 <c>[[NEXT]]</c> 的回复拆成多条 QQ 消息依次发送。</para>
    /// </summary>
    public static List<string> SplitReply(string text, string separator = AttachmentSeparator)
    {
        if (text.Length == 0)
        {
            return new List<string>();
        }

        return text
            .Split(separator, StringSplitOptions.None)
            .Select(part => part.Trim())
            .Where(part => part.Length > 0)
            .ToList();
    }

    private static void AddAttachments(JsonObject message, string field, string urlField, IReadOnlyList<string>? urls)
    {
        if (urls is null || urls.Count == 0)
        {
            return;
        }

        var array = new JsonArray();
        foreach (var url in urls)
        {
            array.Add(new JsonObject
            {
                [urlField] = new JsonObject { ["url"] = url },
            });
        }
        message[field] = array;
    }

    private static string ToBase36(long value)
    {
        if (value == 0)
        {
            return "0";
        }

        var builder = new StringBuilder();
        var current = value;
        while (current > 0)
        {
            var digit = (int)(current % 36);
            builder.Insert(0, digit < 10
                ? (char)('0' + digit)
                : (char)('a' + digit - 10));
            current /= 36;
        }

        return builder.ToString();
    }
}
