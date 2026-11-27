/**
 * QQPilot 扩展示例：Chat Completion 中转。
 *
 *   QQPilot ──POST /v1/chat/completions──▶ 本服务 ⇄ 另一个 URL（真正的模型）
 *            ◀────────── 回复 ─────────────┘
 *
 * 想改行为，只需要改下面标了「扩展点」的地方；协议解析都在 qqpilot.ts 里。
 */

import { H3, serve } from "h3";
import {
    authorize,
    buildChatCompletionResponse,
    forwardChatCompletion,
    getInputMessages,
    getLatestUserMessage,
    getReplyMessage,
    loadConfig,
    type ChatCompletionResponse,
    type QQPilotConfig,
    type QQPilotInput,
    type ReplyMessage,
} from "./qqpilot";

const MAX_LOG_CHARS = 80;

function truncate(text: string, length = MAX_LOG_CHARS): string {
    const singleLine = text.replace(/\s+/g, " ").trim();
    return singleLine.length <= length ? singleLine : `${singleLine.slice(0, length)}…`;
}

function logInput(input: QQPilotInput): void {
    console.log(
        `[qqpilot] ← model=${input.model || "(未指定)"} messages=${input.chatContent.length} stream=${input.stream}`,
    );
    const latest = getLatestUserMessage(input);
    if (latest !== undefined) {
        console.log(`[qqpilot]   最新消息 ${latest.username || "?"}: ${truncate(latest.content)}`);
    }
}

function logReply(reply: ReplyMessage): void {
    console.log(
        `[qqpilot] → ${truncate(reply.content) || "(空文本)"}` +
            `（图片 ${reply.images.length} / 音频 ${reply.audios.length} / 文件 ${reply.files.length}）`,
    );
}

/** 原样回传上游响应（状态码 + content-type + body）。 */
function passthrough(response: Response): Response {
    const headers = new Headers();
    const contentType = response.headers.get("content-type");
    if (contentType !== null) {
        headers.set("content-type", contentType);
    }
    return new Response(response.body, { status: response.status, headers });
}

function jsonError(status: number, message: string): Response {
    return Response.json({ error: { message, type: "qqpilot_extension_error" } }, { status });
}

/**
 * 建 h3 应用。抽成函数是为了测试能直接 `app.fetch(request)`，
 * 而不用真的监听端口。
 */
export function createApp(config: QQPilotConfig): H3 {
    return new H3()
        .get("/", () => {
            return (
                `QQPilot extension is running.\n` +
                `POST /v1/chat/completions -> ${config.upstream.server}\n` +
                `GET /health\n`
            );
        })
        .get("/health", () => ({
            status: "ok",
            upstream: config.upstream.server,
            model: config.upstream.model || null,
            auth: config.token !== "",
        }))
        .post("/v1/chat/completions", async (event) => {
            if (!authorize(event, config.token)) {
                return jsonError(401, "Unauthorized");
            }

            /* ---------------- 1. 获取输入消息 ---------------- */
            let input: QQPilotInput;
            try {
                input = getInputMessages(await event.req.arrayBuffer());
            } catch (error) {
                return jsonError(400, (error as Error).message);
            }
            logInput(input);

            /* ---------------- 2. 组装要发给上游的请求 ----------------
             * 默认原样转发 QQPilot 的请求体，只按需覆盖 model。
             * 如果想改 system 提示词 / 截断历史 / 过滤消息，改这里：
             *
             *   import { buildMessages } from "./qqpilot";
             *   const body = {
             *       ...input.raw,
             *       messages: buildMessages({
             *           system: "你是一个简洁的助手",
             *           chatContent: input.chatContent.slice(-20),
             *       }),
             *   };
             */
            const body: Record<string, unknown> = { ...input.raw };
            if (config.upstream.model !== "") {
                body["model"] = config.upstream.model;
            }

            /* ---------------- 3. 中转到另一个 URL ---------------- */
            let upstream: Response;
            try {
                upstream = await forwardChatCompletion(body, config, {
                    authorization: event.req.headers.get("authorization"),
                });
            } catch (error) {
                console.error(`[qqpilot] ${(error as Error).message}`);
                return jsonError(502, (error as Error).message);
            }

            const contentType = upstream.headers.get("content-type") ?? "";
            const isEventStream = contentType.toLowerCase().includes("text/event-stream");
            if (!upstream.ok || isEventStream) {
                // 错误响应和流式响应都原样回传，避免破坏 QQPilot 的解析。
                return passthrough(upstream);
            }

            const rawText = await upstream.text();
            if (rawText.trim() === "") {
                return jsonError(502, "上游返回了空响应");
            }

            let data: ChatCompletionResponse;
            try {
                data = JSON.parse(rawText) as ChatCompletionResponse;
            } catch {
                // 不是 JSON 就原样回传（例如某些代理返回 HTML）。
                return new Response(rawText, {
                    status: upstream.status,
                    headers: { "content-type": contentType || "text/plain; charset=utf-8" },
                });
            }

            /* ---------------- 4. 获取返回消息 ---------------- */
            const reply = getReplyMessage(data);
            logReply(reply);

            /* ---------------- 5. 可选：改写回复 ----------------
             * 
             *  比如把文本换成语音、追加图片、按 [[NEXT]] 拆成多条：
             *
             *   import { buildChatCompletionResponse } from "./qqpilot";
             *   return buildChatCompletionResponse("", { audios: [audioDataUrl] });
             *
             *  直接return data;就是返回上游的回复
            */
            return buildChatCompletionResponse(reply.content+"喵~");

        });
}

if (import.meta.main) {
    const config = await loadConfig();
    serve(createApp(config), { port: config.port, hostname: config.host });
    console.log(`[qqpilot] 监听 http://${config.host}:${config.port}`);
    console.log(`[qqpilot] 上游 ${config.upstream.server}`);
    console.log(`[qqpilot] QQPilot 的“服务器”填 http://${config.host}:${config.port}/v1`);
}
