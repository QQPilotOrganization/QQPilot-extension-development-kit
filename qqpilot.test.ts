import { afterAll, describe, expect, test } from "bun:test";
import { joinUrl, loadConfig } from "./qqpilot";
import {
    buildChatCompletionResponse,
    buildMessages,
    getInputMessages,
    getLatestUserMessage,
    getReplyMessage,
    parseMessages,
    splitReply,
    type ChatCompletionRequest,
    type QQPilotConfig,
} from "./qqpilot";
import { createApp } from "./index";

const MESSAGE_A = "[time]\n11-25 23:03:42 \n\n [username] \n A \n\n [content] \n 你好\n";
const MESSAGE_B = "[time]\n11-27 18:35:33 \n\n [username] \n B \n\n [content] \n 在吗\n";

describe("parseMessages", () => {
    test("解析带标记的单条消息", () => {
        const messages = parseMessages(MESSAGE_A);
        expect(messages).toHaveLength(1);
        expect(messages[0]?.time).toBe("11-25 23:03:42");
        expect(messages[0]?.username).toBe("A");
        expect(messages[0]?.content).toBe("你好");
        expect(messages[0]?.ownByMyself).toBe(false);
    });

    test("一段文本里有多条消息", () => {
        const messages = parseMessages(MESSAGE_A + MESSAGE_B);
        expect(messages.map((item) => item.username)).toEqual(["A", "B"]);
        expect(messages.map((item) => item.content)).toEqual(["你好", "在吗"]);
    });

    test("没有标记的文本整段作为 content", () => {
        const messages = parseMessages("普通回复");
        expect(messages).toHaveLength(1);
        expect(messages[0]?.content).toBe("普通回复");
    });
});

describe("getInputMessages", () => {
    const request: ChatCompletionRequest = {
        model: "demo-model",
        stream: false,
        messages: [
            { role: "system", content: "你的名字是猫娘 neko" },
            {
                role: "user",
                content: [
                    { type: "text", text: MESSAGE_A },
                    {
                        type: "image_url",
                        image_url: { url: "data:image/jpeg;base64,AAAA" },
                    },
                ],
            },
            { role: "assistant", content: "你好呀" },
        ],
    };

    const input = getInputMessages(new TextEncoder().encode(JSON.stringify(request)));

    test("提取 system 与 model", () => {
        expect(input.system).toBe("你的名字是猫娘 neko");
        expect(input.model).toBe("demo-model");
        expect(input.stream).toBe(false);
    });

    test("用户消息带图片、assistant 标记为 ownByMyself", () => {
        expect(input.chatContent).toHaveLength(2);
        expect(input.chatContent[0]?.username).toBe("A");
        expect(input.chatContent[0]?.images).toEqual(["data:image/jpeg;base64,AAAA"]);
        expect(input.chatContent[0]?.ownByMyself).toBe(false);
        expect(input.chatContent[1]?.content).toBe("你好呀");
        expect(input.chatContent[1]?.ownByMyself).toBe(true);
    });

    test("getLatestUserMessage 跳过 assistant", () => {
        expect(getLatestUserMessage(input)?.content).toBe("你好");
    });

    test("空请求体会报错", () => {
        expect(() => getInputMessages(undefined)).toThrow("请求体为空");
        expect(() => getInputMessages("not json")).toThrow("不是合法 JSON");
    });
});

describe("buildMessages", () => {
    test("还原成 OpenAI messages", () => {
        const input = getInputMessages(
            new TextEncoder().encode(
                JSON.stringify({
                    messages: [
                        { role: "system", content: "sys" },
                        {
                            role: "user",
                            content: [
                                { type: "text", text: MESSAGE_A },
                                { type: "image_url", image_url: { url: "https://example.com/a.png" } },
                            ],
                        },
                        { role: "assistant", content: "在的" },
                    ],
                }),
            ),
        );

        const messages = buildMessages({
            system: "新提示词",
            chatContent: input.chatContent,
        });

        expect(messages).toHaveLength(3);
        expect(messages[0]).toEqual({ role: "system", content: "新提示词" });

        const user = messages[1];
        expect(user?.role).toBe("user");
        const parts = user?.content;
        expect(Array.isArray(parts)).toBe(true);
        if (Array.isArray(parts)) {
            expect(parts[0]).toMatchObject({ type: "text" });
            expect(parts[0]?.text).toContain("[username] \n A");
            expect(parts[1]).toEqual({
                type: "image_url",
                image_url: { url: "https://example.com/a.png" },
            });
        }

        expect(messages[2]).toEqual({ role: "assistant", content: "在的" });
    });
});

describe("getReplyMessage", () => {
    test("解析文本与三类附件", () => {
        const response = buildChatCompletionResponse("你好", {
            model: "m",
            images: ["https://example.com/1.png"],
            audios: ["data:audio/wav;base64,AAAA"],
            files: ["https://example.com/a.txt"],
            reasoning: "思考中",
        });

        const reply = getReplyMessage(response);
        expect(reply.content).toBe("你好");
        expect(reply.reasoning).toBe("思考中");
        expect(reply.images).toEqual(["https://example.com/1.png"]);
        expect(reply.audios).toEqual(["data:audio/wav;base64,AAAA"]);
        expect(reply.files).toEqual(["https://example.com/a.txt"]);
        expect(reply.finishReason).toBe("stop");
    });

    test("兼容上游原始附件写法", () => {
        const reply = getReplyMessage({
            choices: [
                {
                    message: {
                        role: "assistant",
                        content: null,
                        images: [{ image_url: { url: "https://example.com/2.png" } }],
                        audios: [{ b64_json: "AAAA" }],
                    },
                },
            ],
        });
        expect(reply.content).toBe("");
        expect(reply.images).toEqual(["https://example.com/2.png"]);
        expect(reply.audios).toEqual(["data:application/octet-stream;base64,AAAA"]);
    });
});

describe("工具函数", () => {
    test("joinUrl 兼容三种上游写法", () => {
        expect(joinUrl("https://api.deepseek.com", "/v1/chat/completions")).toBe(
            "https://api.deepseek.com/v1/chat/completions",
        );
        expect(joinUrl("https://api.deepseek.com/v1", "/v1/chat/completions")).toBe(
            "https://api.deepseek.com/v1/chat/completions",
        );
        expect(joinUrl("https://api.deepseek.com/v1/chat/completions", "/v1/chat/completions")).toBe(
            "https://api.deepseek.com/v1/chat/completions",
        );
    });

    test("splitReply 按 [[NEXT]] 拆分", () => {
        expect(splitReply("第一句[[NEXT]] 第二句 [[NEXT]] ")).toEqual(["第一句", "第二句"]);
    });

    test("loadConfig 读取仓库里的 config.json", async () => {
        const config = await loadConfig();
        expect(config.port).toBeGreaterThan(0);
        expect(config.upstream.server).toContain("://");
    });
});

function testConfig(upstream: string, token = ""): QQPilotConfig {
    return {
        host: "127.0.0.1",
        port: 0,
        token,
        upstream: {
            server: upstream,
            apiKey: "",
            model: "",
            timeoutSeconds: 10,
            headers: {},
        },
    };
}

describe("createApp 集成测试", () => {
    let server: ReturnType<typeof Bun.serve> | undefined;

    afterAll(() => {
        server?.stop(true);
    });

    test("鉴权、转发、返回回复", async () => {
        let forwarded: ChatCompletionRequest | undefined;
        server = Bun.serve({
            port: 0,
            async fetch(request) {
                forwarded = (await request.json()) as ChatCompletionRequest;
                return Response.json({
                    id: "chatcmpl-test",
                    object: "chat.completion",
                    created: 0,
                    model: "mock",
                    choices: [
                        {
                            index: 0,
                            message: { role: "assistant", content: "收到" },
                            finish_reason: "stop",
                        },
                    ],
                    usage: { prompt_tokens: 1, completion_tokens: 1, total_tokens: 2 },
                });
            },
        });

        const config = testConfig(`http://127.0.0.1:${server.port}`, "secret");
        const app = createApp(config);

        const unauthorized = await app.fetch(
            new Request("http://localhost/v1/chat/completions", {
                method: "POST",
                body: JSON.stringify({ messages: [] }),
            }),
        );
        expect(unauthorized.status).toBe(401);

        const response = await app.fetch(
            new Request("http://localhost/v1/chat/completions", {
                method: "POST",
                headers: {
                    "content-type": "application/json",
                    authorization: "Bearer secret",
                },
                body: JSON.stringify({
                    model: "gpt-test",
                    messages: [{ role: "user", content: MESSAGE_A }],
                }),
            }),
        );

        expect(response.status).toBe(200);
        const data = (await response.json()) as {
            choices: Array<{ message: { content: string } }>;
        };
        expect(data.choices[0]?.message.content).toBe("收到");
        expect(forwarded?.model).toBe("gpt-test");
        expect(forwarded?.messages?.[0]?.role).toBe("user");
    });

    test("上游失败时返回 502", async () => {
        const config = testConfig("http://127.0.0.1:1", "");
        const app = createApp(config);
        const response = await app.fetch(
            new Request("http://localhost/v1/chat/completions", {
                method: "POST",
                body: JSON.stringify({ messages: [{ role: "user", content: MESSAGE_A }] }),
            }),
        );
        expect(response.status).toBe(502);
    });
});
