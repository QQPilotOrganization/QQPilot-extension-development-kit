namespace QQPilot.ExtensionKit;

/// <summary>上游模型服务的配置。</summary>
public sealed class UpstreamConfig
{
    /// <summary>真正的模型服务地址：站点根、带 /v1，或完整 endpoint 都可以。</summary>
    public string Server { get; set; } = "https://api.deepseek.com";

    /// <summary>上游 Key。留空 = 透传 QQPilot 发来的 Authorization。</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>覆盖请求里的 model。留空 = 使用 QQPilot 传来的 model。</summary>
    public string Model { get; set; } = "";

    /// <summary>上游请求超时（秒）。</summary>
    public int TimeoutSeconds { get; set; } = 300;

    /// <summary>额外请求头，会原样带到上游。</summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>本服务的运行配置，对应模板里的 <c>config.json</c>。</summary>
public sealed class QQPilotConfig
{
    /// <summary>监听地址。</summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>监听端口。</summary>
    public int Port { get; set; } = 9600;

    /// <summary>本服务自己的鉴权 token。留空 = 不校验。</summary>
    public string Token { get; set; } = "";

    public UpstreamConfig Upstream { get; set; } = new();

    /// <summary>一份全新的默认配置（每次调用都是新实例，可安全修改）。</summary>
    public static QQPilotConfig CreateDefault() => new();
}
