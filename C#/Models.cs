using System.Text.Json.Nodes;

namespace QQPilot.ExtensionKit;

/// <summary>一条从聊天记录里解析出来的消息。</summary>
public sealed class ChatContent
{
    /// <summary>发送时间，如 <c>11-25 23:03:42</c>；assistant 消息可能为空。</summary>
    public string Time { get; set; } = "";

    /// <summary>发送者昵称；assistant 消息为空。</summary>
    public string Username { get; set; } = "";

    /// <summary>纯文本内容（不含 [time] / [username] 标记）。</summary>
    public string Content { get; set; } = "";

    /// <summary>图片地址列表，支持 data URL 与 http(s) URL。</summary>
    public List<string> Images { get; } = new();

    /// <summary>是否是「自己发的」消息，true 对应 role=assistant。</summary>
    public bool OwnByMyself { get; set; }
}

/// <summary>解析后的 QQPilot 输入。</summary>
public sealed class QQPilotInput
{
    /// <summary>请求里的 model（可能为空）。</summary>
    public string Model { get; init; } = "";

    /// <summary>system 提示词；多条 system 会用换行拼接。</summary>
    public string SystemPrompt { get; init; } = "";

    /// <summary>全部聊天消息，按时间顺序。</summary>
    public List<ChatContent> ChatContent { get; init; } = new();

    /// <summary>是否要求流式返回。</summary>
    public bool Stream { get; init; }

    /// <summary>原始请求体，转发时可原样保留工具、temperature 等字段。</summary>
    public JsonObject Raw { get; init; } = new();
}

/// <summary>从回复里提炼出来的、方便使用的结构。</summary>
public sealed class ReplyMessage
{
    public string Role { get; init; } = "assistant";

    /// <summary>正文，可能为空（只有图片/语音时）。</summary>
    public string Content { get; init; } = "";

    /// <summary>思维链（如果上游给了 reasoning_content）。</summary>
    public string Reasoning { get; init; } = "";

    /// <summary>图片地址列表。</summary>
    public List<string> Images { get; init; } = new();

    /// <summary>音频地址列表。</summary>
    public List<string> Audios { get; init; } = new();

    /// <summary>文件地址列表。</summary>
    public List<string> Files { get; init; } = new();

    public string FinishReason { get; init; } = "";

    /// <summary>原始响应，改写时可以基于它做浅拷贝。</summary>
    public JsonObject? Raw { get; init; }
}

/// <summary>构造回复时的可选参数。</summary>
public sealed class ReplyOptions
{
    public string? Model { get; init; }
    public string? Reasoning { get; init; }
    public IReadOnlyList<string>? Images { get; init; }
    public IReadOnlyList<string>? Audios { get; init; }
    public IReadOnlyList<string>? Files { get; init; }
    public string? FinishReason { get; init; }
    public JsonNode? Usage { get; init; }

    /// <summary>额外合并进响应顶层的字段。</summary>
    public JsonObject? Extra { get; init; }
}
