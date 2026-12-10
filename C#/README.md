# QQPilot 扩展开发生成器（C# / ASP.NET Core 版）

把 [QQPilot-extension-development-kit](https://github.com/QQPilotOrganization/QQPilot)（TypeScript 模板）
移植到 .NET 10 / C# 的版本：同样是「Chat Completion 中转」模板，可以直接跑。

```
QQPilot ──POST /v1/chat/completions──▶ 本服务(127.0.0.1:9600) ──▶ 另一个 URL（真正的模型）
          ◀──── content / images / audios / files ────────────────┘
```

QQPilot 会把聊天记录解析成 OpenAI 兼容的 `messages` 发过来；本服务解析这些消息、
按需改写后转发到上游，再把上游的回复交回 QQPilot。协议层把「取输入消息」
「取回复消息」「拼上游请求」「构造回复」都封装成了方法，扩展作者只需要在
`AppBuilder.cs` 的两个扩展点里写自己的逻辑。

## 快速开始

```powershell
dotnet run
```

启动后：

- 服务地址：`http://127.0.0.1:9600`
- 健康检查：`GET /health`
- QQPilot 侧：`option3` → **服务器** 填 `http://127.0.0.1:9600/v1`；
  **API Key** 填真实上游的 Key（默认会透传给上游）。

> QQPilot 会在服务器地址后拼 `/chat/completions`，所以填到 `/v1` 为止。

需要 .NET 10 SDK。

想先手动看一眼转发效果，可以起一个假上游，或者在 `config.json` 里把
`upstream.server` 指向本地服务，然后用 `sample-request.json` 发一份样例：

```powershell
curl.exe -X POST http://127.0.0.1:9600/v1/chat/completions `
  -H "Content-Type: application/json" --data-binary "@sample-request.json"
```

## 配置文件 `config.json`

```json
{
  "host": "127.0.0.1",
  "port": 9600,
  "token": "",
  "upstream": {
    "server": "https://api.deepseek.com",
    "apiKey": "",
    "model": "",
    "timeoutSeconds": 300,
    "headers": {}
  }
}
```

| 字段 | 说明 |
|---|---|
| `host` / `port` | 监听地址与端口。也兼容旧写法 `post`。 |
| `token` | 本服务自己的鉴权 token，留空表示不校验。QQPilot 会把它当 API Key 以 `Bearer` 发出。 |
| `upstream.server` | 真正的模型地址。站点根 `https://api.deepseek.com`、带版本 `https://api.deepseek.com/v1`、完整端点 `.../v1/chat/completions` 都可以。 |
| `upstream.apiKey` | 留空 = **透传 QQPilot 发来的 Authorization**；填写则使用这里的 Key。 |
| `upstream.model` | 留空 = 使用 QQPilot 传来的 model；填写则强制覆盖。 |
| `upstream.timeoutSeconds` | 上游超时，默认 300 秒。 |
| `upstream.headers` | 额外请求头，会原样加到上游请求上。 |

环境变量优先级更高：`QQPILOT_CONFIG`、`QQPILOT_HOST`、`QQPILOT_PORT`、
`QQPILOT_TOKEN`、`QQPILOT_UPSTREAM`、`QQPILOT_API_KEY`。

## API 一览

命名空间统一是 `QQPilot.ExtensionKit`；`QQPilotConfig` 对应模板里的 `QQPilotConfig` 接口。

### 配置与鉴权

| 方法 | 说明 |
|---|---|
| `ConfigLoader.Load(path?)` | 读取 `config.json`、套用环境变量，返回 `QQPilotConfig`。 |
| `Authorization.Authorize(header, token)` | 校验请求的 `Authorization`，兼容 `Bearer` 前缀与裸 token。 |

### 获取输入消息

| 方法 / 类型 | 说明 |
|---|---|
| `MessageParser.GetInputMessages(body)` | 解析请求体，返回 `QQPilotInput`：`Model`、`SystemPrompt`、`ChatContent`、`Stream`、`Raw`。 |
| `MessageParser.ParseMessages(text)` | 解析带 `[time]` / `[username]` / `[content]` 标记的文本，支持一段里有多条消息。 |
| `MessageParser.GetLatestUserMessage(input)` | 取最近一条「别人发的」消息。 |
| `MessageParser.ContentToText(content)` | 从字符串或 OpenAI 分段数组里取纯文本。 |
| `MessageParser.CollectImageUrls(content)` | 取分段数组里的所有 `image_url`。 |
| `ChatContent` | 单条聊天消息：`Time` / `Username` / `Content` / `Images` / `OwnByMyself`。 |

### 构造上游请求

| 方法 / 类型 | 说明 |
|---|---|
| `PromptBuilder.BuildMessages(input)` | 把 `system + chatContent` 还原成 OpenAI `messages`（图片会变成 `image_url` 分段），返回 `JsonArray`。 |
| `PromptBuilder.FormatChatContent(item)` | 把一条消息还原成 QQPilot 的标记文本。 |
| `UrlHelper.JoinUrl(base, path)` | 拼上游地址，自动避免重复的 `/v1`、`/api`。 |
| `UpstreamClient.ForwardChatCompletionAsync(body, config, authorization?)` | POST 到上游并返回原生 `HttpResponseMessage`；流式响应不会被消费。 |

### 获取返回消息

| 方法 / 类型 | 说明 |
|---|---|
| `ReplyBuilder.GetReplyMessage(response)` | 返回 `ReplyMessage`：`Content`、`Reasoning`、`Images`、`Audios`、`Files`、`FinishReason`、`Raw`。 |
| `ReplyBuilder.CollectAttachmentUrls(value)` | 解析 `images` / `audios` / `files` 的多种写法（`{image_url:{url}}`、`{url}`、字符串、`{b64_json}`）。 |
| `ReplyBuilder.BuildChatCompletionResponse(content, options?)` | 构造一条 QQPilot 能直接用的完整响应（`JsonObject`）。 |
| `ReplyBuilder.SplitReply(text, separator?)` | 按 `[[NEXT]]` 拆分回复（QQPilot 会拆成多条 QQ 消息发送）。 |

### 宿主

| 方法 | 说明 |
|---|---|
| `AppBuilder.CreateApp(config)` | 建 `WebApplication`：`GET /`、`GET /health`、`POST /v1/chat/completions`。测试可以直接 `CreateApp(config).StartAsync()`，监听 0 端口。 |

## 扩展点（改 `AppBuilder.cs`）

### 1. 改写输入：换 system、截断历史、过滤消息

```csharp
var body = new JsonObject
{
    ["model"] = "my-model",
    ["messages"] = PromptBuilder.BuildMessages(
        "你是一个简洁的助手，回复不要超过 50 字。",
        input.ChatContent.TakeLast(20)),
};
```

不自己拼 `body` 时，默认直接转发 `input.Raw`，QQPilot 的 `extra.json`
字段（tools、temperature 等）都会原样保留。

### 2. 改写回复：追加图片 / 换成语音 / 拆多条

```csharp
// 纯语音回复（需要 QQPilot 开启“下载远程音频”）
var response = ReplyBuilder.BuildChatCompletionResponse("", new ReplyOptions
{
    Audios = new[] { $"data:audio/wav;base64,{base64}" },
});

// 文本 + 图片
var response = ReplyBuilder.BuildChatCompletionResponse(reply.Content, new ReplyOptions
{
    Images = new[] { "https://example.com/pic.png" },
});

// 按 [[NEXT]] 拆成多条消息（正文里保留标记即可）
var response = ReplyBuilder.BuildChatCompletionResponse(
    string.Join("[[NEXT]]", ReplyBuilder.SplitReply(reply.Content)));
```

### 3. 直接透传

默认行为就是透传：只覆盖 `model`（如果配置了），其余请求体原样发给上游；
上游回复只取 `choices[0].message.content` 重新包成标准响应，其它字段原样回传。

> TypeScript 版 `index.ts` 最后一行演示了 `reply.content + "喵~"` 这种改写；
> 这里把改写留在注释里，默认按模板测试的预期做透传。想试的话把
> `BuildChatCompletionResponse(reply.Content)` 换成
> `BuildChatCompletionResponse(reply.Content + "喵~")` 即可。

## QQPilot 协议细节

- **用户消息**：`content` 是字符串，格式为
  `[time]\n11-25 23:03:42 \n\n [username] \n A \n\n [content] \n 你好\n`；
  带图片时 `content` 是分段数组：`{type:"text"}` + `{type:"image_url"}`。
- **自己发的消息**：`role: "assistant"`，`content` 是普通文本。
- **system**：`role: "system"`，内容由 QQPilot 的 `system.txt` / 配置决定。
- **回复**：读取 `choices[0].message.content`；另外支持
  `message.images` / `audios` / `files`，元素形如
  `{ "image_url": { "url": "data:image/...;base64,..." } }`。
- `stream` QQPilot 默认是 `false`；模板对 `text/event-stream` 响应直接透传，不做改写。

## 测试

```powershell
dotnet run --project tests/QQPilotExtensionKit.Tests   # 16 个用例：解析 / 拼装 / 回复 / 转发 / 鉴权 / 集成
dotnet test                                            # .NET 10 的 Microsoft.Testing.Platform 模式
```

`dotnet test` 依赖测试运行器的 IPC（命名管道）；如果所在环境不允许，用上面的
`dotnet run` 跑同一个测试程序即可。

每个用例与 TypeScript 模板的 `qqpilot.test.ts` 一一对应，另外多补了一个
`Authorization` 的用例。

## 目录结构

```
Program.cs                 # 入口：读配置、起 Kestrel
AppBuilder.cs              # HTTP 入口 + 两个扩展点（对应 index.ts）
ConfigModels.cs            # QQPilotConfig / UpstreamConfig
ConfigLoader.cs            # config.json + 环境变量（对应 loadConfig）
Authorization.cs           # Bearer / 裸 token 校验（对应 authorize）
Models.cs                  # ChatContent / QQPilotInput / ReplyMessage / ReplyOptions
JsonHelpers.cs             # JSON 小工具与序列化选项
MessageParser.cs           # 输入解析（对应 getInputMessages / parseMessages）
PromptBuilder.cs           # 还原 messages（对应 buildMessages / formatChatContent）
UrlHelper.cs               # joinUrl
UpstreamClient.cs          # forwardChatCompletion
ReplyBuilder.cs            # 回复解析与构造（对应 getReplyMessage / buildChatCompletionResponse / splitReply）
config.json                # 运行配置
sample-request.json        # QQPilot 请求样例（调试用，对应模板的 dest.json）
LICENSE                    # CC0 1.0（与原模板一致）
tests/QQPilotExtensionKit.Tests/   # xunit v3 测试（对应 qqpilot.test.ts）
```

## 注意

- `config.json` 里的 `apiKey` 是明文，不要提交到公开仓库；通常留空透传即可。
- 本模板只处理 `POST /v1/chat/completions`，其它路径返回 404。
- 上游返回非 JSON（例如 HTML 错误页）时原样回传，方便排查。
- 日志只打印消息摘要；需要完整请求体时可以在 `AppBuilder.cs` 里加
  `Console.WriteLine(input.Raw.ToJsonString(QQPilotJson.Options))`。
