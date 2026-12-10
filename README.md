# QQPilot 扩展开发生成器（Chat Completion 中转模板）

一个可以直接跑的 [QQPilot](https://github.com/QQPilotOrganization/QQPilot) 扩展模板：

```
QQPilot ──POST /v1/chat/completions──▶ 本服务(127.0.0.1:9600) ──▶ 另一个 URL（真正的模型）
          ◀──── content / images / audios / files ────────────────┘
```

QQPilot 会把聊天记录解析成 OpenAI 兼容的 `messages` 发过来；本服务解析这些消息、
按需改写后转发到上游，再把上游的回复交回 QQPilot。

分为C#，Typescript两个版本。