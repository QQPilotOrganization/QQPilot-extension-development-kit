using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace QQPilot.ExtensionKit;

/// <summary>
/// QQPilot 输入协议：把请求体里的 messages 还原成 system + 聊天记录。
/// </summary>
public static class MessageParser
{
    private static readonly Regex MessagePattern = new(
        @"\[\s*time\s*\]\s*(?<time>.*?)\s*\[\s*username\s*\]\s*(?<username>.*?)\s*\[\s*content\s*\]\s*(?<content>.*?)(?=\s*\[\s*time\s*\]|$)",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>生成 <c>MM-dd HH:mm:ss</c> 格式的当前时间，与 QQPilot 的格式一致。</summary>
    public static string GetTime(DateTime? date = null)
    {
        var value = date ?? DateTime.Now;
        return value.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 解析一段带 <c>[time]</c> / <c>[username]</c> / <c>[content]</c> 标记的文本。
    /// <para>没有标记的文本（通常是 assistant 的回复）会整段作为一条 content。</para>
    /// </summary>
    public static List<ChatContent> ParseMessages(string text)
    {
        var result = new List<ChatContent>();

        foreach (Match match in MessagePattern.Matches(text))
        {
            var groups = match.Groups;
            var time = groups["time"].Value.Trim();
            result.Add(new ChatContent
            {
                Time = time.Length > 0 ? time : GetTime(),
                Username = groups["username"].Value.Trim(),
                Content = groups["content"].Value.Trim(),
                OwnByMyself = false,
            });
        }

        if (result.Count == 0 && text.Trim().Length > 0)
        {
            result.Add(new ChatContent
            {
                Time = GetTime(),
                Username = "",
                Content = text.Trim(),
                OwnByMyself = false,
            });
        }

        return result;
    }

    /// <summary>取出 content（字符串或分段数组）里的纯文本。</summary>
    public static string ContentToText(JsonNode? content)
    {
        if (content is JsonValue stringValue && stringValue.TryGetValue<string>(out var directText))
        {
            return directText;
        }

        if (content is not JsonArray parts)
        {
            return "";
        }

        var texts = new List<string>();
        foreach (var part in parts)
        {
            if (part is JsonValue partValue && partValue.TryGetValue<string>(out var partText))
            {
                texts.Add(partText);
                continue;
            }

            if (part is not JsonObject partObject)
            {
                continue;
            }

            var type = JsonHelpers.AsString(partObject["type"]);
            var textNode = partObject["text"];
            var contentNode = partObject["content"];

            if (type == "text" || textNode is not null || contentNode is not null)
            {
                var value = JsonHelpers.AsString(textNode) ?? JsonHelpers.AsString(contentNode);
                if (!string.IsNullOrEmpty(value))
                {
                    texts.Add(value);
                }
            }
        }

        return string.Join("\n", texts);
    }

    /// <summary>取出 content 分段里所有图片的 URL。</summary>
    public static List<string> CollectImageUrls(JsonNode? content)
    {
        var urls = new List<string>();
        if (content is not JsonArray parts)
        {
            return urls;
        }

        foreach (var part in parts)
        {
            if (part is not JsonObject partObject)
            {
                continue;
            }

            var type = JsonHelpers.AsString(partObject["type"]);
            var imageNode = partObject["image_url"];
            if (type == "image_url" || imageNode is not null)
            {
                var url = JsonHelpers.UrlOf(imageNode);
                if (url is not null)
                {
                    urls.Add(url);
                }
            }
        }

        return urls;
    }

    /// <summary>
    /// 解析 QQPilot 发来的请求体，得到 system、聊天消息、model 等。
    /// <para>
    /// 这是扩展的「输入接口」：拿到结构化数据后，你可以改写、过滤、落库，
    /// 再交给 <see cref="PromptBuilder.BuildMessages(QQPilotInput)"/> 重新拼成上游请求，
    /// 或直接用 <see cref="QQPilotInput.Raw"/> 转发。
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentException">请求体为空。</exception>
    /// <exception cref="FormatException">请求体不是合法 JSON。</exception>
    public static QQPilotInput GetInputMessages(string? rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            throw new ArgumentException("请求体为空");
        }

        JsonNode? json;
        try
        {
            json = JsonNode.Parse(rawBody);
        }
        catch (JsonException error)
        {
            throw new FormatException($"请求体不是合法 JSON: {error.Message}", error);
        }

        var request = json as JsonObject ?? new JsonObject();
        var messages = request["messages"] as JsonArray ?? new JsonArray();

        var systemParts = new List<string>();
        var chatContent = new List<ChatContent>();

        foreach (var node in messages)
        {
            if (node is not JsonObject message)
            {
                continue;
            }

            var role = JsonHelpers.AsString(message["role"]);
            var text = ContentToText(message["content"]);
            var images = CollectImageUrls(message["content"]);

            if (role == "system")
            {
                if (text.Trim().Length > 0)
                {
                    systemParts.Add(text.Trim());
                }
                continue;
            }

            if (role == "assistant")
            {
                if (text.Trim().Length == 0 && images.Count == 0)
                {
                    continue;
                }

                var own = new ChatContent
                {
                    Time = GetTime(),
                    Username = "",
                    Content = text.Trim(),
                    OwnByMyself = true,
                };
                own.Images.AddRange(images);
                chatContent.Add(own);
                continue;
            }

            // 其它 role（user / tool / ...）都按「别人发的消息」处理。
            if (text.Trim().Length == 0)
            {
                if (images.Count > 0)
                {
                    var imageOnly = new ChatContent
                    {
                        Time = GetTime(),
                        Username = "",
                        Content = "",
                        OwnByMyself = false,
                    };
                    imageOnly.Images.AddRange(images);
                    chatContent.Add(imageOnly);
                }
                continue;
            }

            var parsed = ParseMessages(text);
            if (parsed.Count > 0)
            {
                parsed[^1].Images.AddRange(images);
            }
            chatContent.AddRange(parsed);
        }

        return new QQPilotInput
        {
            Model = JsonHelpers.AsString(request["model"]) ?? "",
            SystemPrompt = string.Join("\n", systemParts),
            ChatContent = chatContent,
            Stream = request["stream"] is JsonValue streamValue
                && streamValue.TryGetValue<bool>(out var stream)
                && stream,
            Raw = request,
        };
    }

    /// <summary>取最近一条「别人发的」消息。</summary>
    public static ChatContent? GetLatestUserMessage(QQPilotInput input)
    {
        for (var index = input.ChatContent.Count - 1; index >= 0; index--)
        {
            var item = input.ChatContent[index];
            if (!item.OwnByMyself)
            {
                return item;
            }
        }
        return null;
    }
}
