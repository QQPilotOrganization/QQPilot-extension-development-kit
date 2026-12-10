# QQPilot 扩展开发生成器（Chat Completion 中转模板）

一个可以直接跑的 [QQPilot](https://github.com/QQPilotOrganization/QQPilot) 扩展模板：

```
QQPilot ──POST /v1/chat/completions──▶ 本服务(127.0.0.1:9600) ──▶ 另一个 URL（真正的模型）
          ◀──── content / images / audios / files ────────────────┘
```

QQPilot 会把聊天记录解析成 OpenAI 兼容的 `messages` 发过来；本服务解析这些消息、
按需改写后转发到上游，再把上游的回复交回 QQPilot。`qqpilot.ts` 把「取输入消息」
「取回复消息」「拼上游请求」「构造回复」都封装成了函数，扩展作者只需要在
`index.ts` 的两个扩展点里写自己的逻辑。

## 快速开始

```bash
bun install
bun run index.ts
```

启动后：

- 服务地址：`http://127.0.0.1:9600`
- 健康检查：`GET /health`
- QQPilot 侧：`option3` → **服务器** 填 `http://127.0.0.1:9600/v1`；
  **API Key** 填真实上游的 Key（默认会透传给上游）。

> QQPilot 会在服务器地址后拼 `/chat/completions`，所以填到 `/v1` 为止。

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

## `qqpilot.ts` API

### 配置与鉴权

| 函数 | 说明 |
|---|---|
| `loadConfig(path?)` | 读取 `config.json`、套用环境变量，返回 `QQPilotConfig`。 |
| `authorize(event, token)` | 校验请求的 `Authorization`，兼容 `Bearer` 前缀与裸 token。 |

### 获取输入消息

| 函数 / 类型 | 说明 |
|---|---|
| `getInputMessages(rawBody)`（别名 `parseIncoming`） | 解析请求体，返回 `QQPilotInput`：`model`、`system`、`chatContent[]`、`stream`、`raw`。 |
| `parseMessages(text)` | 解析带 `[time]` / `[username]` / `[content]` 标记的文本，支持一段里有多条消息。 |
| `getLatestUserMessage(input)` | 取最近一条「别人发的」消息。 |
| `contentToText(content)` | 从字符串或 OpenAI 分段数组里取纯文本。 |
| `collectImageUrls(content)` | 取分段数组里的所有 `image_url`。 |
| `ChatContent` | 单条聊天消息：`time` / `username` / `content` / `images` / `ownByMyself`。 |

### 构造上游请求

| 函数 / 类型 | 说明 |
|---|---|
| `buildMessages(input)` | 把 `system + chatContent` 还原成 OpenAI `messages`（图片会变成 `image_url` 分段）。 |
| `formatChatContent(item)` | 把一条消息还原成 QQPilot 的标记文本。 |
| `joinUrl(base, path)` | 拼上游地址，自动避免重复的 `/v1`、`/api`。 |
| `forwardChatCompletion(body, config, options?)` | POST 到上游并返回原生 `Response`；流式响应不会被消费。 |

### 获取返回消息

| 函数 / 类型 | 说明 |
|---|---|
| `getReplyMessage(response)` | 返回 `ReplyMessage`：`content`、`reasoning`、`images`、`audios`、`files`、`finishReason`、`raw`。 |
| `collectAttachmentUrls(value)` | 解析 `images` / `audios` / `files` 的多种写法（`{image_url:{url}}`、`{url}`、字符串、`{b64_json}`）。 |
| `buildChatCompletionResponse(content, options?)` | 构造一条 QQPilot 能直接用的完整响应。 |
| `splitReply(text, separator?)` | 按 `[[NEXT]]` 拆分回复（QQPilot 会拆成多条 QQ 消息发送）。 |

## 扩展点（改 `index.ts`）

### 1. 改写输入：换 system、截断历史、过滤消息

```ts
import { buildMessages } from "./qqpilot";

const body = {
    ...input.raw,
    model: "my-model",
    messages: buildMessages({
        system: "你是一个简洁的助手，回复不要超过 50 字。",
        chatContent: input.chatContent.slice(-20),
    }),
};
```

不调用 `buildMessages` 时，默认直接转发 `input.raw`，QQPilot 的 `extra.json`
字段（tools、temperature 等）都会原样保留。

### 2. 改写回复：追加图片 / 换成语音 / 拆多条

```ts
import { buildChatCompletionResponse, splitReply } from "./qqpilot";

// 纯语音回复（需要 QQPilot 开启“下载远程音频”）
return buildChatCompletionResponse("", {
    audios: [`data:audio/wav;base64,${base64}`],
});

// 文本 + 图片
return buildChatCompletionResponse(reply.content, {
    images: ["https://example.com/pic.png"],
});

// 按 [[NEXT]] 拆成多条消息（正文里保留标记即可）
return buildChatCompletionResponse(splitReply(reply.content).join("[[NEXT]]"));
```

### 3. 直接透传

默认行为就是透传：只覆盖 `model`（如果配置了），其余请求体与上游响应原样往返。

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

```bash
bun test          # 15 个用例：解析 / 拼装 / 回复 / 转发 / 鉴权
bun node_modules/typescript/bin/tsc --noEmit
```

## 目录结构

```
index.ts        # HTTP 入口 + 两个扩展点
qqpilot.ts      # 协议层：配置、鉴权、输入解析、上游转发、回复解析
qqpilot.test.ts # Bun 测试
config.json     # 运行配置
dest.json       # QQPilot 实际发出的请求样例（调试用）
```

## 注意

- `config.json` 里的 `apiKey` 是明文，不要提交到公开仓库；通常留空透传即可。
- 本模板只处理 `POST /v1/chat/completions`，其它路径会交给 h3 返回 404。
- 上游返回非 JSON（例如 HTML 错误页）时原样回传，方便排查。
- 日志只打印消息摘要；需要完整请求体时可以在 `index.ts` 里加
  `console.log(JSON.stringify(input.raw, null, 2))`。
