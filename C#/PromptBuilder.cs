using System.Text.Json.Nodes;

namespace QQPilot.ExtensionKit;

/// <summary>把解析后的聊天记录重新拼成 OpenAI messages。</summary>
public static class PromptBuilder
{
    /// <summary>
    /// 把一条 <see cref="ChatContent"/> 还原成 QQPilot 使用的文本格式。
    /// <para>assistant 消息直接返回正文，不加标记。</para>
    /// </summary>
    public static string FormatChatContent(ChatContent content)
    {
        if (content.OwnByMyself)
        {
            return content.Content;
        }

        var time = content.Time.Length == 0 ? MessageParser.GetTime() : content.Time;
        return $"[time]\n{time} \n\n [username] \n {content.Username} \n\n [content] \n {content.Content}\n";
    }

    /// <summary>
    /// 把解析后的聊天记录重新拼成 OpenAI messages。
    /// <para>
    /// 想让上游收到「干净」的对话（例如换一套 system 提示词、只保留最近 N 条）
    /// 时用这个方法，再配合 <see cref="UpstreamClient.ForwardChatCompletionAsync"/>。
    /// </para>
    /// </summary>
    public static JsonArray BuildMessages(QQPilotInput input)
        => BuildMessages(input.SystemPrompt, input.ChatContent);

    /// <inheritdoc cref="BuildMessages(QQPilotInput)"/>
    public static JsonArray BuildMessages(string systemPrompt, IEnumerable<ChatContent> chatContent)
    {
        var messages = new JsonArray();

        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            messages.Add(TextMessage("system", systemPrompt));
        }

        foreach (var item in chatContent)
        {
            var text = FormatChatContent(item);
            var hasText = text.Trim().Length > 0;
            var hasImages = item.Images.Count > 0;

            if (!hasText && !hasImages)
            {
                continue;
            }

            if (item.OwnByMyself)
            {
                if (hasText)
                {
                    messages.Add(TextMessage("assistant", text));
                }
                continue;
            }

            if (!hasImages)
            {
                messages.Add(TextMessage("user", text));
                continue;
            }

            var parts = new JsonArray();
            if (hasText)
            {
                parts.Add(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text,
                });
            }

            foreach (var url in item.Images)
            {
                parts.Add(new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject { ["url"] = url },
                });
            }

            messages.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = parts,
            });
        }

        return messages;
    }

    private static JsonObject TextMessage(string role, string content)
    {
        return new JsonObject
        {
            ["role"] = role,
            ["content"] = content,
        };
    }
}
