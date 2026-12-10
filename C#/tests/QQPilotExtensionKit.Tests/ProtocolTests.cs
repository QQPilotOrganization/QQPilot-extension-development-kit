using System.Text.Json.Nodes;
using QQPilot.ExtensionKit;
using Xunit;

namespace QQPilot.ExtensionKit.Tests;

public class ProtocolTests
{
    private const string MessageA = "[time]\n11-25 23:03:42 \n\n [username] \n A \n\n [content] \n 你好\n";
    private const string MessageB = "[time]\n11-27 18:35:33 \n\n [username] \n B \n\n [content] \n 在吗\n";

    /* ------------------------------ 输入解析 ------------------------------ */

    [Fact]
    public void ParseMessages_ParsesSingleMarkedMessage()
    {
        var messages = MessageParser.ParseMessages(MessageA);

        var message = Assert.Single(messages);
        Assert.Equal("11-25 23:03:42", message.Time);
        Assert.Equal("A", message.Username);
        Assert.Equal("你好", message.Content);
        Assert.False(message.OwnByMyself);
        Assert.Empty(message.Images);
    }

    [Fact]
    public void ParseMessages_ParsesMultipleMessagesInOneText()
    {
        var messages = MessageParser.ParseMessages(MessageA + MessageB);

        Assert.Equal(2, messages.Count);
        Assert.Equal(new[] { "A", "B" }, messages.Select(item => item.Username));
        Assert.Equal(new[] { "你好", "在吗" }, messages.Select(item => item.Content));
    }

    [Fact]
    public void ParseMessages_TreatsUnmarkedTextAsSingleContent()
    {
        var messages = MessageParser.ParseMessages("普通回复");

        var message = Assert.Single(messages);
        Assert.Equal("普通回复", message.Content);
        Assert.Equal("", message.Username);
    }

    [Fact]
    public void GetInputMessages_ExtractsSystemAndModel()
    {
        var input = ParseSampleRequest();

        Assert.Equal("你的名字是猫娘 neko", input.SystemPrompt);
        Assert.Equal("demo-model", input.Model);
        Assert.False(input.Stream);
    }

    [Fact]
    public void GetInputMessages_AttachesImagesAndMarksOwnMessages()
    {
        var input = ParseSampleRequest();

        Assert.Equal(2, input.ChatContent.Count);

        var user = input.ChatContent[0];
        Assert.Equal("A", user.Username);
        Assert.Equal("你好", user.Content);
        Assert.Equal(new[] { "data:image/jpeg;base64,AAAA" }, user.Images);
        Assert.False(user.OwnByMyself);

        var own = input.ChatContent[1];
        Assert.Equal("你好呀", own.Content);
        Assert.True(own.OwnByMyself);
    }

    [Fact]
    public void GetLatestUserMessage_SkipsAssistantMessages()
    {
        var input = ParseSampleRequest();

        Assert.Equal("你好", MessageParser.GetLatestUserMessage(input)?.Content);
    }

    [Fact]
    public void GetInputMessages_RejectsEmptyOrInvalidBody()
    {
        Assert.Throws<ArgumentException>(() => MessageParser.GetInputMessages(null));
        Assert.Throws<ArgumentException>(() => MessageParser.GetInputMessages("   "));
        Assert.Throws<FormatException>(() => MessageParser.GetInputMessages("not json"));
    }

    /* ------------------------------ 上游请求 ------------------------------ */

    [Fact]
    public void BuildMessages_RestoresOpenAiMessages()
    {
        var input = MessageParser.GetInputMessages(new JsonObject
        {
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = "sys" },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = MessageA },
                        new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject { ["url"] = "https://example.com/a.png" },
                        },
                    },
                },
                new JsonObject { ["role"] = "assistant", ["content"] = "在的" },
            },
        }.ToJsonString());

        var messages = PromptBuilder.BuildMessages("新提示词", input.ChatContent);

        Assert.Equal(3, messages.Count);

        var system = messages[0]!.AsObject();
        Assert.Equal("system", system["role"]!.GetValue<string>());
        Assert.Equal("新提示词", system["content"]!.GetValue<string>());

        var user = messages[1]!.AsObject();
        Assert.Equal("user", user["role"]!.GetValue<string>());
        var parts = user["content"]!.AsArray();
        Assert.Equal("text", parts[0]!["type"]!.GetValue<string>());
        Assert.Contains("[username] \n A", parts[0]!["text"]!.GetValue<string>());
        Assert.Equal("https://example.com/a.png", parts[1]!["image_url"]!["url"]!.GetValue<string>());

        var own = messages[2]!.AsObject();
        Assert.Equal("assistant", own["role"]!.GetValue<string>());
        Assert.Equal("在的", own["content"]!.GetValue<string>());
    }

    [Fact]
    public void JoinUrl_HandlesThreeUpstreamStyles()
    {
        Assert.Equal(
            "https://api.deepseek.com/v1/chat/completions",
            UrlHelper.JoinUrl("https://api.deepseek.com", "/v1/chat/completions"));
        Assert.Equal(
            "https://api.deepseek.com/v1/chat/completions",
            UrlHelper.JoinUrl("https://api.deepseek.com/v1", "/v1/chat/completions"));
        Assert.Equal(
            "https://api.deepseek.com/v1/chat/completions",
            UrlHelper.JoinUrl("https://api.deepseek.com/v1/chat/completions", "/v1/chat/completions"));
    }

    /* ------------------------------ 回复解析 ------------------------------ */

    [Fact]
    public void GetReplyMessage_ParsesTextAndThreeAttachmentKinds()
    {
        var response = ReplyBuilder.BuildChatCompletionResponse("你好", new ReplyOptions
        {
            Model = "m",
            Reasoning = "思考中",
            Images = new[] { "https://example.com/1.png" },
            Audios = new[] { "data:audio/wav;base64,AAAA" },
            Files = new[] { "https://example.com/a.txt" },
        });

        var reply = ReplyBuilder.GetReplyMessage(response);

        Assert.Equal("你好", reply.Content);
        Assert.Equal("思考中", reply.Reasoning);
        Assert.Equal(new[] { "https://example.com/1.png" }, reply.Images);
        Assert.Equal(new[] { "data:audio/wav;base64,AAAA" }, reply.Audios);
        Assert.Equal(new[] { "https://example.com/a.txt" }, reply.Files);
        Assert.Equal("stop", reply.FinishReason);
    }

    [Fact]
    public void GetReplyMessage_AcceptsUpstreamAttachmentShapes()
    {
        var reply = ReplyBuilder.GetReplyMessage(JsonNode.Parse("""
            {
              "choices": [
                {
                  "message": {
                    "role": "assistant",
                    "content": null,
                    "images": [{ "image_url": { "url": "https://example.com/2.png" } }],
                    "audios": [{ "b64_json": "AAAA" }]
                  }
                }
              ]
            }
            """));

        Assert.Equal("", reply.Content);
        Assert.Equal(new[] { "https://example.com/2.png" }, reply.Images);
        Assert.Equal(new[] { "data:application/octet-stream;base64,AAAA" }, reply.Audios);
    }

    [Fact]
    public void SplitReply_SplitsOnNextMarker()
    {
        Assert.Equal(
            new[] { "第一句", "第二句" },
            ReplyBuilder.SplitReply("第一句[[NEXT]] 第二句 [[NEXT]] "));
    }

    /* ------------------------------ 配置与鉴权 ------------------------------ */

    [Fact]
    public void ConfigLoader_ReadsRepositoryConfigFile()
    {
        var config = ConfigLoader.Load();

        Assert.True(config.Port > 0);
        Assert.Contains("://", config.Upstream.Server);
    }

    [Fact]
    public void Authorization_AcceptsBearerAndBareToken()
    {
        Assert.True(Authorization.Authorize(null, ""));
        Assert.False(Authorization.Authorize(null, "secret"));
        Assert.True(Authorization.Authorize("Bearer secret", "secret"));
        Assert.True(Authorization.Authorize("secret", "secret"));
        Assert.False(Authorization.Authorize("Bearer other", "secret"));
    }

    /* ------------------------------ 工具 ------------------------------ */

    private static QQPilotInput ParseSampleRequest()
    {
        var request = new JsonObject
        {
            ["model"] = "demo-model",
            ["stream"] = false,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = "你的名字是猫娘 neko" },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = MessageA },
                        new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64,AAAA" },
                        },
                    },
                },
                new JsonObject { ["role"] = "assistant", ["content"] = "你好呀" },
            },
        };

        return MessageParser.GetInputMessages(request.ToJsonString());
    }
}
