/**
 * QQPilot 扩展开发工具箱 —— 协议层。
 *
 * QQPilot 会在发送前把聊天记录拼成 OpenAI Chat Completion 格式：
 *
 *   - 每条「别人发的」消息是一段带标记的文本：
 *       [time]\n11-25 23:03:42 \n\n [username] \n A \n\n [content] \n 你好\n
 *   - 每条「自己发的」消息是普通的 assistant 文本；
 *   - 图片放在 content 的 `image_url` 分段里（data URL 或 http URL）；
 *   - 回复读取 `choices[0].message.content`，另外支持 message 上的
 *     `images` / `audios` / `files` 三类附件。
 *
 * 本文件把上面这些细节都封装好了，index.ts 只需要「拿到输入 → 转发 → 拿回复」。
 */

import { readFile } from "node:fs/promises";
import type { H3Event, EventHandlerRequest } from "h3";

/* ============================== 配置 ============================== */

export interface UpstreamConfig {
    /** 真正的模型服务地址：站点根、带 /v1，或完整 endpoint 都可以。 */
    server: string;
    /** 上游 Key。留空 = 透传 QQPilot 发来的 Authorization。 */
    apiKey: string;
    /** 覆盖请求里的 model。留空 = 使用 QQPilot 传来的 model。 */
    model: string;
    /** 上游请求超时（秒）。 */
    timeoutSeconds: number;
    /** 额外请求头，会原样带到上游。 */
    headers: Record<string, string>;
}

export interface QQPilotConfig {
    /** 监听地址。 */
    host: string;
    /** 监听端口。 */
    port: number;
    /** 本服务自己的鉴权 token。留空 = 不校验。 */
    token: string;
    upstream: UpstreamConfig;
}

export const DEFAULT_CONFIG: QQPilotConfig = {
    host: "127.0.0.1",
    port: 9600,
    token: "",
    upstream: {
        server: "https://api.deepseek.com",
        apiKey: "",
        model: "",
        timeoutSeconds: 300,
        headers: {},
    },
};

function asRecord(value: unknown): Record<string, unknown> {
    return value !== null && typeof value === "object" && !Array.isArray(value)
        ? (value as Record<string, unknown>)
        : {};
}

function pickString(value: unknown): string | undefined {
    if (typeof value === "string" && value.trim() !== "") {
        return value;
    }
    return undefined;
}

function pickNumber(value: unknown): number | undefined {
    if (typeof value === "number" && Number.isFinite(value)) {
        return value;
    }
    if (typeof value === "string" && value.trim() !== "" && Number.isFinite(Number(value))) {
        return Number(value);
    }
    return undefined;
}

/**
 * 读取配置文件（默认 `config.json`），并套用环境变量。
 *
 * 环境变量优先级最高：`QQPILOT_CONFIG` / `QQPILOT_HOST` / `QQPILOT_PORT` /
 * `QQPILOT_TOKEN` / `QQPILOT_UPSTREAM` / `QQPILOT_API_KEY`。
 */
export async function loadConfig(path = process.env["QQPILOT_CONFIG"] ?? "config.json"): Promise<QQPilotConfig> {
    let raw: Record<string, unknown> = {};
    try {
        const text = (await readFile(path, "utf8")).trim();
        if (text !== "") {
            raw = asRecord(JSON.parse(text));
        }
    } catch (error) {
        const code = (error as { code?: string }).code;
        if (code === "ENOENT") {
            console.warn(`[qqpilot] 没有找到配置文件 ${path}，使用默认配置。`);
        } else if (code === undefined) {
            // JSON.parse 抛出的语法错误
            throw new Error(`配置文件 ${path} 不是合法 JSON: ${(error as Error).message}`);
        } else {
            throw new Error(`读取配置文件 ${path} 失败: ${(error as Error).message}`);
        }
    }

    const upstreamRaw = asRecord(raw["upstream"]);
    const env = process.env;

    return {
        host: pickString(env["QQPILOT_HOST"]) ?? pickString(raw["host"]) ?? DEFAULT_CONFIG.host,
        port:
            pickNumber(env["QQPILOT_PORT"]) ??
            pickNumber(raw["port"]) ??
            pickNumber(raw["post"]) ??
            DEFAULT_CONFIG.port,
        token: pickString(env["QQPILOT_TOKEN"]) ?? pickString(raw["token"]) ?? DEFAULT_CONFIG.token,
        upstream: {
            server:
                pickString(env["QQPILOT_UPSTREAM"]) ??
                pickString(upstreamRaw["server"]) ??
                DEFAULT_CONFIG.upstream.server,
            apiKey:
                pickString(env["QQPILOT_API_KEY"]) ??
                pickString(upstreamRaw["apiKey"]) ??
                pickString(upstreamRaw["api_key"]) ??
                DEFAULT_CONFIG.upstream.apiKey,
            model: pickString(upstreamRaw["model"]) ?? DEFAULT_CONFIG.upstream.model,
            timeoutSeconds:
                pickNumber(upstreamRaw["timeoutSeconds"]) ??
                pickNumber(upstreamRaw["timeout"]) ??
                DEFAULT_CONFIG.upstream.timeoutSeconds,
            headers: {
                ...DEFAULT_CONFIG.upstream.headers,
                ...(asRecord(upstreamRaw["headers"]) as Record<string, string>),
            },
        },
    };
}

/* ============================== 鉴权 ============================== */

/**
 * 校验 QQPilot 发来的 Authorization。
 *
 * QQPilot 配置里填的 API Key 会以 `Bearer <token>` 发出；这里也兼容不带
 * `Bearer ` 前缀的裸 token。`token === ""` 表示不校验。
 */
export function authorize(request: H3Event<EventHandlerRequest>, token: string): boolean {
    if (token === "") {
        return true;
    }
    const header = request.req.headers.get("authorization");
    if (header === null) {
        return false;
    }
    const value = header.toLowerCase().startsWith("bearer ")
        ? header.slice("bearer ".length).trim()
        : header.trim();
    return value === token;
}

/* ============================ 消息类型 ============================ */

export type ChatRole = "system" | "user" | "assistant" | "tool" | "function";

/** 一条从聊天记录里解析出来的消息。 */
export interface ChatContent {
    /** 发送时间，如 `11-25 23:03:42`；assistant 消息可能为空。 */
    time: string;
    /** 发送者昵称；assistant 消息为空。 */
    username: string;
    /** 纯文本内容（不含 [time] / [username] 标记）。 */
    content: string;
    /** 图片地址列表，支持 data URL 与 http(s) URL。 */
    images: string[];
    /** 是否是「自己发的」消息，true 对应 role=assistant。 */
    ownByMyself: boolean;
}

/** OpenAI Chat Completion 的 content 分段。 */
export interface ChatCompletionContentPart {
    type?: string;
    text?: string;
    /** 兼容部分文档里用 content 表示文本的写法。 */
    content?: string;
    image_url?: { url?: string } | string;
    audio_url?: { url?: string } | string;
    video_url?: { url?: string } | string;
    [key: string]: unknown;
}

/** OpenAI Chat Completion 的一条 message。 */
export interface ChatCompletionMessage {
    role: ChatRole;
    content?: string | ChatCompletionContentPart[] | null;
    [key: string]: unknown;
}

/** QQPilot 发来的请求体（OpenAI 兼容，允许任意额外字段）。 */
export interface ChatCompletionRequest {
    model?: string;
    messages?: ChatCompletionMessage[];
    stream?: boolean;
    [key: string]: unknown;
}

/** 解析后的 QQPilot 输入。 */
export interface QQPilotInput {
    /** 请求里的 model（可能为空）。 */
    model: string;
    /** system 提示词；多条 system 会用换行拼接。 */
    system: string;
    /** 全部聊天消息，按时间顺序。 */
    chatContent: ChatContent[];
    /** 是否要求流式返回。 */
    stream: boolean;
    /** 原始请求体，转发时可原样保留工具、temperature 等字段。 */
    raw: ChatCompletionRequest;
}

/** 一条回复里的附件（图片 / 音频 / 文件）。 */
export interface ReplyAttachment {
    url: string;
}

/** 上游返回的 OpenAI Chat Completion 响应（字段都可缺省）。 */
export interface ChatCompletionResponse {
    id?: string;
    object?: string;
    created?: number;
    model?: string;
    choices?: Array<{
        index?: number;
        message?: ChatCompletionMessage & {
            reasoning_content?: string | null;
            images?: unknown;
            audios?: unknown;
            files?: unknown;
        };
        finish_reason?: string | null;
    }>;
    usage?: {
        prompt_tokens?: number;
        completion_tokens?: number;
        total_tokens?: number;
        [key: string]: unknown;
    };
    [key: string]: unknown;
}

/** 从回复里提炼出来的、方便使用的结构。 */
export interface ReplyMessage {
    role: "assistant";
    /** 正文，可能为空（只有图片/语音时）。 */
    content: string;
    /** 思维链（如果上游给了 reasoning_content）。 */
    reasoning: string;
    /** 图片地址列表。 */
    images: string[];
    /** 音频地址列表。 */
    audios: string[];
    /** 文件地址列表。 */
    files: string[];
    finishReason: string;
    /** 原始响应，改写时可以基于它做浅拷贝。 */
    raw: ChatCompletionResponse;
}

/* ============================ 输入解析 ============================ */

const MESSAGE_PATTERN =
    /\[\s*time\s*\]\s*(?<time>.*?)\s*\[\s*username\s*\]\s*(?<username>.*?)\s*\[\s*content\s*\]\s*(?<content>.*?)(?=\s*\[\s*time\s*\]|$)/gis;

/** 生成 `MM-dd HH:mm:ss` 格式的当前时间，与 QQPilot 的格式一致。 */
export function getTime(date = new Date()): string {
    const pad = (value: number) => value.toString().padStart(2, "0");
    return `${pad(date.getMonth() + 1)}-${pad(date.getDate())} ${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`;
}

/**
 * 解析一段带 `[time]` / `[username]` / `[content]` 标记的文本。
 *
 * 没有标记的文本（通常是 assistant 的回复）会整段作为一条 content。
 */
export function parseMessages(text: string): ChatContent[] {
    const result: ChatContent[] = [];
    for (const match of text.matchAll(MESSAGE_PATTERN)) {
        const groups = match.groups;
        if (!groups) {
            continue;
        }
        result.push({
            time: (groups["time"] ?? "").trim() || getTime(),
            username: (groups["username"] ?? "").trim(),
            content: (groups["content"] ?? "").trim(),
            images: [],
            ownByMyself: false,
        });
    }
    if (result.length === 0 && text.trim() !== "") {
        result.push({
            time: getTime(),
            username: "",
            content: text.trim(),
            images: [],
            ownByMyself: false,
        });
    }
    return result;
}

/** 取出 content（字符串或分段数组）里的纯文本。 */
export function contentToText(content: ChatCompletionMessage["content"]): string {
    if (typeof content === "string") {
        return content;
    }
    if (!Array.isArray(content)) {
        return "";
    }
    const parts: string[] = [];
    for (const part of content) {
        if (typeof part === "string") {
            parts.push(part);
            continue;
        }
        if (part.type === "text" || part.text !== undefined || part.content !== undefined) {
            const text = part.text ?? part.content;
            if (typeof text === "string" && text !== "") {
                parts.push(text);
            }
        }
    }
    return parts.join("\n");
}

function urlOf(value: unknown): string | undefined {
    if (typeof value === "string") {
        return value !== "" ? value : undefined;
    }
    if (value !== null && typeof value === "object") {
        const url = (value as { url?: unknown }).url;
        if (typeof url === "string" && url !== "") {
            return url;
        }
    }
    return undefined;
}

/** 取出 content 分段里所有图片的 URL。 */
export function collectImageUrls(content: ChatCompletionMessage["content"]): string[] {
    if (!Array.isArray(content)) {
        return [];
    }
    const urls: string[] = [];
    for (const part of content) {
        if (typeof part === "string") {
            continue;
        }
        if (part.type === "image_url" || part.image_url !== undefined) {
            const url = urlOf(part.image_url);
            if (url) {
                urls.push(url);
            }
        }
    }
    return urls;
}

function parseJsonBody(rawBody: ArrayBuffer | Uint8Array | string | undefined): unknown {
    if (rawBody === undefined) {
        throw new Error("请求体为空");
    }
    const text = typeof rawBody === "string" ? rawBody : new TextDecoder().decode(rawBody);
    if (text.trim() === "") {
        throw new Error("请求体为空");
    }
    try {
        return JSON.parse(text);
    } catch (error) {
        throw new Error(`请求体不是合法 JSON: ${(error as Error).message}`);
    }
}

/**
 * 解析 QQPilot 发来的请求体，得到 system、聊天消息、model 等。
 *
 * 这是扩展的「输入接口」：拿到结构化数据后，你可以改写、过滤、落库，
 * 再交给 `buildMessages()` 重新拼成上游请求，或直接用 `input.raw` 转发。
 */
export function getInputMessages(
    rawBody: ArrayBuffer | Uint8Array | string | undefined,
): QQPilotInput {
    const json = parseJsonBody(rawBody);
    const request = asRecord(json) as ChatCompletionRequest;

    const messages = Array.isArray(request.messages) ? request.messages : [];
    const systemParts: string[] = [];
    const chatContent: ChatContent[] = [];

    for (const message of messages) {
        if (message === null || typeof message !== "object") {
            continue;
        }
        const role = message.role;
        const text = contentToText(message.content);
        const images = collectImageUrls(message.content);

        if (role === "system") {
            if (text.trim() !== "") {
                systemParts.push(text.trim());
            }
            continue;
        }

        if (role === "assistant") {
            if (text.trim() === "" && images.length === 0) {
                continue;
            }
            chatContent.push({
                time: getTime(),
                username: "",
                content: text.trim(),
                images,
                ownByMyself: true,
            });
            continue;
        }

        // 其它 role（user / tool / ...）都按「别人发的消息」处理。
        if (text.trim() === "") {
            if (images.length > 0) {
                chatContent.push({
                    time: getTime(),
                    username: "",
                    content: "",
                    images,
                    ownByMyself: false,
                });
            }
            continue;
        }

        const parsed = parseMessages(text);
        const last = parsed.at(-1);
        if (last !== undefined) {
            last.images.push(...images);
        }
        chatContent.push(...parsed);
    }

    return {
        model: typeof request.model === "string" ? request.model : "",
        system: systemParts.join("\n"),
        chatContent,
        stream: request.stream === true,
        raw: request,
    };
}

/** `getInputMessages` 的旧名字，保留兼容。 */
export const parseIncoming = getInputMessages;

/** 取最近一条「别人发的」消息。 */
export function getLatestUserMessage(input: QQPilotInput): ChatContent | undefined {
    for (let index = input.chatContent.length - 1; index >= 0; index -= 1) {
        const item = input.chatContent[index];
        if (item !== undefined && !item.ownByMyself) {
            return item;
        }
    }
    return undefined;
}

/* ============================ 上游请求 ============================ */

/**
 * 把一条 ChatContent 还原成 QQPilot 使用的文本格式。
 *
 * assistant 消息直接返回正文，不加标记。
 */
export function formatChatContent(content: ChatContent): string {
    if (content.ownByMyself) {
        return content.content;
    }
    const time = content.time === "" ? getTime() : content.time;
    return `[time]\n${time} \n\n [username] \n ${content.username} \n\n [content] \n ${content.content}\n`;
}

/**
 * 把解析后的聊天记录重新拼成 OpenAI messages。
 *
 * 想让上游收到「干净」的对话（例如换一套 system 提示词、只保留最近 N 条）
 * 时用这个函数，再配合 `forwardChatCompletion()`。
 */
export function buildMessages(input: Pick<QQPilotInput, "system" | "chatContent">): ChatCompletionMessage[] {
    const messages: ChatCompletionMessage[] = [];
    if (input.system.trim() !== "") {
        messages.push({ role: "system", content: input.system });
    }

    for (const item of input.chatContent) {
        const text = formatChatContent(item);
        const hasText = text.trim() !== "";
        const hasImages = item.images.length > 0;

        if (!hasText && !hasImages) {
            continue;
        }

        if (item.ownByMyself) {
            if (hasText) {
                messages.push({ role: "assistant", content: text });
            }
            continue;
        }

        if (hasImages) {
            const parts: ChatCompletionContentPart[] = [];
            if (hasText) {
                parts.push({ type: "text", text });
            }
            for (const url of item.images) {
                parts.push({ type: "image_url", image_url: { url } });
            }
            messages.push({ role: "user", content: parts });
        } else {
            messages.push({ role: "user", content: text });
        }
    }

    return messages;
}

/**
 * 拼接上游地址，并避免重复的 `/v1`、`/api` 前缀。
 *
 * 兼容三种写法：`https://host`、`https://host/v1`、
 * `https://host/v1/chat/completions`。
 */
export function joinUrl(base: string, path: string): string {
    const trimmed = base.replace(/\/+$/, "");
    const [pathOnly = "", query] = path.split("?", 2);
    let suffix = pathOnly.startsWith("/") ? pathOnly : `/${pathOnly}`;

    if (trimmed.endsWith("/chat/completions") && suffix.endsWith("/chat/completions")) {
        return query === undefined ? trimmed : `${trimmed}?${query}`;
    }

    for (const prefix of ["/v1", "/api"]) {
        if (trimmed.endsWith(prefix) && suffix.startsWith(`${prefix}/`)) {
            suffix = suffix.slice(prefix.length);
            break;
        }
    }

    return query === undefined ? `${trimmed}${suffix}` : `${trimmed}${suffix}?${query}`;
}

/** 从 `Authorization: Bearer xxx` 里取出 token。 */
function tokenFromHeader(header: string | null | undefined): string {
    if (typeof header !== "string") {
        return "";
    }
    const value = header.trim();
    return value.toLowerCase().startsWith("bearer ")
        ? value.slice("bearer ".length).trim()
        : value;
}

export interface ForwardOptions {
    /**
     * QQPilot 请求里的 Authorization，原样传入即可。
     * 当 `config.upstream.apiKey` 为空时用它访问上游。
     */
    authorization?: string | null;
}

/**
 * 把请求转发到真正的上游，返回原生 `Response`。
 *
 * - 默认使用 `config.upstream.apiKey`；留空则透传 QQPilot 的 Authorization。
 * - 流式响应不会被消费，直接由调用方回传。
 * - 网络错误会抛出带地址的 Error，交给 index.ts 转成 502。
 */
export async function forwardChatCompletion(
    body: unknown,
    config: QQPilotConfig,
    options: ForwardOptions = {},
): Promise<Response> {
    const url = joinUrl(config.upstream.server, "/v1/chat/completions");
    const headers: Record<string, string> = {
        "content-type": "application/json; charset=utf-8",
        accept: "application/json",
        ...config.upstream.headers,
    };

    const apiKey = config.upstream.apiKey || tokenFromHeader(options.authorization);
    if (apiKey !== "") {
        headers["authorization"] = `Bearer ${apiKey}`;
    }

    const timeout = Math.max(1, config.upstream.timeoutSeconds) * 1000;

    try {
        return await fetch(url, {
            method: "POST",
            headers,
            body: JSON.stringify(body),
            signal: AbortSignal.timeout(timeout),
        });
    } catch (error) {
        throw new Error(`请求上游 ${url} 失败: ${(error as Error).message}`);
    }
}

/* ============================ 回复解析 ============================ */

/**
 * 从 `images` / `audios` / `files` 里取出 URL 列表。
 *
 * 兼容 `{ "image_url": { "url": "..." } }`、`{ "url": "..." }`、
 * 纯字符串以及 `{ "b64_json": "..." }` 几种写法。
 */
export function collectAttachmentUrls(value: unknown): string[] {
    if (!Array.isArray(value)) {
        return [];
    }
    const urls: string[] = [];
    for (const item of value) {
        if (typeof item === "string") {
            if (item !== "") {
                urls.push(item);
            }
            continue;
        }
        if (item === null || typeof item !== "object") {
            continue;
        }
        const record = item as Record<string, unknown>;
        const direct = urlOf(record["url"]);
        if (direct !== undefined) {
            urls.push(direct);
            continue;
        }
        let found = false;
        for (const key of ["image_url", "audio_url", "file_url", "video_url"]) {
            const url = urlOf(record[key]);
            if (url !== undefined) {
                urls.push(url);
                found = true;
                break;
            }
        }
        if (found) {
            continue;
        }
        const base64 = record["b64_json"];
        if (typeof base64 === "string" && base64 !== "") {
            urls.push(`data:application/octet-stream;base64,${base64}`);
        }
    }
    return urls;
}

/**
 * 解析上游返回的响应，这是扩展的「输出接口」。
 *
 * 不管上游是 OpenAI 原生响应，还是 QQPilot 扩展过的
 * `images` / `audios` / `files`，都会被整理成统一的 `ReplyMessage`。
 */
export function getReplyMessage(response: ChatCompletionResponse): ReplyMessage {
    const choice = response.choices?.[0];
    const message = choice?.message;
    const content = typeof message?.content === "string" ? message.content : "";
    const reasoning =
        typeof message?.reasoning_content === "string" ? message.reasoning_content : "";

    return {
        role: "assistant",
        content,
        reasoning,
        images: collectAttachmentUrls(message?.images),
        audios: collectAttachmentUrls(message?.audios),
        files: collectAttachmentUrls(message?.files),
        finishReason: typeof choice?.finish_reason === "string" ? choice.finish_reason : "",
        raw: response,
    };
}

export interface ReplyOptions {
    model?: string;
    reasoning?: string;
    images?: string[];
    audios?: string[];
    files?: string[];
    finishReason?: string;
    usage?: ChatCompletionResponse["usage"];
    /** 额外合并进响应顶层的字段。 */
    extra?: Record<string, unknown>;
}

/**
 * 构造一条 QQPilot 能直接使用的 Chat Completion 响应。
 *
 * 例：把上游的纯文本换成语音，或额外附加图片：
 * ```ts
 * buildChatCompletionResponse("", { audios: [dataUrl] })
 * ```
 */
export function buildChatCompletionResponse(
    content: string,
    options: ReplyOptions = {},
): ChatCompletionResponse {
    const message: ChatCompletionMessage = { role: "assistant", content };
    if (options.reasoning !== undefined && options.reasoning !== "") {
        message["reasoning_content"] = options.reasoning;
    }
    if (options.images !== undefined && options.images.length > 0) {
        message["images"] = options.images.map((url) => ({ image_url: { url } }));
    }
    if (options.audios !== undefined && options.audios.length > 0) {
        message["audios"] = options.audios.map((url) => ({ audio_url: { url } }));
    }
    if (options.files !== undefined && options.files.length > 0) {
        message["files"] = options.files.map((url) => ({ file_url: { url } }));
    }

    return {
        id: `chatcmpl-${Date.now().toString(36)}`,
        object: "chat.completion",
        created: Math.floor(Date.now() / 1000),
        model: options.model ?? "qqpilot-extension",
        choices: [
            {
                index: 0,
                message,
                finish_reason: options.finishReason ?? "stop",
            },
        ],
        usage: options.usage ?? { prompt_tokens: 0, completion_tokens: 0, total_tokens: 0 },
        ...options.extra,
    };
}

/**
 * 按 QQPilot 的 `[[NEXT]]` 约定拆分回复。
 *
 * QQPilot 会把包含 `[[NEXT]]` 的回复拆成多条 QQ 消息依次发送。
 */
export function splitReply(text: string, separator = "[[NEXT]]"): string[] {
    return text
        .split(separator)
        .map((part) => part.trim())
        .filter((part) => part !== "");
}
