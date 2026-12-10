using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace QQPilot.ExtensionKit;

/// <summary>
/// QQPilot 扩展示例：Chat Completion 中转。
/// <code>
/// QQPilot ──POST /v1/chat/completions──▶ 本服务 ⇄ 另一个 URL（真正的模型）
///          ◀────────── 回复 ─────────────┘
/// </code>
/// 想改行为，只需要改下面标了「扩展点」的地方；协议解析都在其它文件里。
/// </summary>
public static class AppBuilder
{
    private const int MaxLogChars = 80;

    /// <summary>
    /// 建 Web 应用。抽成方法是为了测试能直接 <c>CreateApp(config).StartAsync()</c>，
    /// 而不用真的守着一个固定端口。
    /// </summary>
    public static WebApplication CreateApp(QQPilotConfig config)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
        });

        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(options => Listen(options, config));

        var app = builder.Build();

        app.MapGet("/", () => Results.Text(
            "QQPilot extension is running.\n" +
            $"POST /v1/chat/completions -> {config.Upstream.Server}\n" +
            "GET /health\n",
            "text/plain; charset=utf-8"));

        app.MapGet("/health", () =>
        {
            var health = new JsonObject
            {
                ["status"] = "ok",
                ["upstream"] = config.Upstream.Server,
                ["model"] = config.Upstream.Model.Length > 0 ? config.Upstream.Model : null,
                ["auth"] = config.Token.Length > 0,
            };
            return Results.Text(health.ToJsonString(QQPilotJson.Options), "application/json; charset=utf-8");
        });

        app.MapPost("/v1/chat/completions", (HttpContext context) => HandleChatCompletionAsync(context, config));

        return app;
    }

    private static void Listen(KestrelServerOptions options, QQPilotConfig config)
    {
        options.AddServerHeader = false;

        if (config.Port == 0)
        {
            options.Listen(IPAddress.Loopback, 0);
            return;
        }

        var host = config.Host.Trim();
        if (host is "" or "0.0.0.0" or "*" or "+")
        {
            options.ListenAnyIP(config.Port);
        }
        else if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            options.ListenLocalhost(config.Port);
        }
        else if (IPAddress.TryParse(host, out var address))
        {
            options.Listen(address, config.Port);
        }
        else
        {
            options.ListenAnyIP(config.Port);
        }
    }

    private static async Task HandleChatCompletionAsync(HttpContext context, QQPilotConfig config)
    {
        var authorization = context.Request.Headers.TryGetValue("Authorization", out var header)
            ? header.ToString()
            : null;

        if (!Authorization.Authorize(authorization, config.Token))
        {
            await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized");
            return;
        }

        string rawBody;
        using (var reader = new StreamReader(context.Request.Body, Encoding.UTF8))
        {
            rawBody = await reader.ReadToEndAsync(context.RequestAborted);
        }

        /* ---------------- 1. 获取输入消息 ---------------- */
        QQPilotInput input;
        try
        {
            input = MessageParser.GetInputMessages(rawBody);
        }
        catch (Exception error) when (error is ArgumentException or FormatException)
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, error.Message);
            return;
        }
        LogInput(input);

        /* ---------------- 2. 组装要发给上游的请求 ----------------
         * 默认原样转发 QQPilot 的请求体，只按需覆盖 model。
         * 如果想改 system 提示词 / 截断历史 / 过滤消息，改这里：
         *
         *   var body = new JsonObject
         *   {
         *       ["model"] = "my-model",
         *       ["messages"] = PromptBuilder.BuildMessages(
         *           "你是一个简洁的助手，回复不要超过 50 字。",
         *           input.ChatContent.TakeLast(20)),
         *   };
         */
        var body = input.Raw.DeepClone().AsObject();
        if (config.Upstream.Model.Length > 0)
        {
            body["model"] = config.Upstream.Model;
        }

        /* ---------------- 3. 中转到另一个 URL ---------------- */
        HttpResponseMessage upstream;
        try
        {
            upstream = await UpstreamClient.ForwardChatCompletionAsync(
                body,
                config,
                authorization,
                context.RequestAborted);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[qqpilot] {error.Message}");
            await WriteErrorAsync(context, StatusCodes.Status502BadGateway, error.Message);
            return;
        }

        using (upstream)
        {
            var contentType = upstream.Content.Headers.ContentType?.ToString() ?? "";
            var isEventStream = contentType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase);

            if (!upstream.IsSuccessStatusCode || isEventStream)
            {
                // 错误响应和流式响应都原样回传，避免破坏 QQPilot 的解析。
                await PassthroughAsync(context, upstream, contentType);
                return;
            }

            var rawText = await upstream.Content.ReadAsStringAsync(context.RequestAborted);
            if (rawText.Trim().Length == 0)
            {
                await WriteErrorAsync(context, StatusCodes.Status502BadGateway, "上游返回了空响应");
                return;
            }

            JsonNode? data;
            try
            {
                data = JsonNode.Parse(rawText);
            }
            catch (JsonException)
            {
                // 不是 JSON 就原样回传（例如某些代理返回 HTML）。
                context.Response.StatusCode = (int)upstream.StatusCode;
                context.Response.ContentType = contentType.Length > 0
                    ? contentType
                    : "text/plain; charset=utf-8";
                await context.Response.WriteAsync(rawText, context.RequestAborted);
                return;
            }

            /* ---------------- 4. 获取返回消息 ---------------- */
            var reply = ReplyBuilder.GetReplyMessage(data);
            LogReply(reply);

            /* ---------------- 5. 可选：改写回复 ----------------
             *  比如把文本换成语音、追加图片、按 [[NEXT]] 拆成多条：
             *
             *    return Results.Text(ReplyBuilder.BuildChatCompletionResponse(
             *        "", new ReplyOptions { Audios = new[] { audioDataUrl } }).ToJsonString());
             *
             *  默认原样返回上游的正文（只保留 content）。
             */
            var response = ReplyBuilder.BuildChatCompletionResponse(reply.Content);
            await WriteJsonAsync(context, StatusCodes.Status200OK, response);
        }
    }

    private static async Task PassthroughAsync(
        HttpContext context,
        HttpResponseMessage upstream,
        string contentType)
    {
        context.Response.StatusCode = (int)upstream.StatusCode;
        if (contentType.Length > 0)
        {
            context.Response.ContentType = contentType;
        }

        // 流式响应要边读边发，不能整体读进内存。
        await using var stream = await upstream.Content.ReadAsStreamAsync(context.RequestAborted);
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, context.RequestAborted);
            if (read == 0)
            {
                break;
            }

            await context.Response.Body.WriteAsync(buffer.AsMemory(0, read), context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
        }
    }

    private static async Task WriteJsonAsync(HttpContext context, int statusCode, JsonNode node)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(node.ToJsonString(QQPilotJson.Options), context.RequestAborted);
    }

    private static Task WriteErrorAsync(HttpContext context, int statusCode, string message)
    {
        var error = new JsonObject
        {
            ["error"] = new JsonObject
            {
                ["message"] = message,
                ["type"] = "qqpilot_extension_error",
            },
        };
        return WriteJsonAsync(context, statusCode, error);
    }

    private static void LogInput(QQPilotInput input)
    {
        Console.WriteLine(
            $"[qqpilot] ← model={(input.Model.Length > 0 ? input.Model : "(未指定)")} " +
            $"messages={input.ChatContent.Count} stream={(input.Stream ? "true" : "false")}");

        var latest = MessageParser.GetLatestUserMessage(input);
        if (latest is not null)
        {
            Console.WriteLine($"[qqpilot]   最新消息 {(latest.Username.Length > 0 ? latest.Username : "?")}: {Truncate(latest.Content)}");
        }
    }

    private static void LogReply(ReplyMessage reply)
    {
        Console.WriteLine(
            $"[qqpilot] → {(Truncate(reply.Content).Length > 0 ? Truncate(reply.Content) : "(空文本)")}" +
            $"（图片 {reply.Images.Count} / 音频 {reply.Audios.Count} / 文件 {reply.Files.Count}）");
    }

    private static string Truncate(string text, int length = MaxLogChars)
    {
        var singleLine = Regex.Replace(text, @"\s+", " ").Trim();
        return singleLine.Length <= length ? singleLine : singleLine[..length] + "…";
    }
}
