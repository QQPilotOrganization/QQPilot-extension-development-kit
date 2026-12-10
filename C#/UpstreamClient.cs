using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace QQPilot.ExtensionKit;

/// <summary>
/// 把请求转发到真正的上游，返回原生 <see cref="HttpResponseMessage"/>。
/// <para>
/// - 默认使用 <see cref="UpstreamConfig.ApiKey"/>；留空则透传 QQPilot 的 Authorization。<br/>
/// - 流式响应不会被消费，直接由调用方回传。<br/>
/// - 网络错误会抛出带地址的异常，交给 <see cref="AppBuilder"/> 转成 502。
/// </para>
/// </summary>
public static class UpstreamClient
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All,
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public static async Task<HttpResponseMessage> ForwardChatCompletionAsync(
        JsonNode? body,
        QQPilotConfig config,
        string? authorizationHeader = null,
        CancellationToken cancellationToken = default)
    {
        var url = UrlHelper.JoinUrl(config.Upstream.Server, "/v1/chat/completions");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(
                QQPilotJson.Serialize(body),
                Encoding.UTF8,
                "application/json"),
        };

        request.Headers.TryAddWithoutValidation("accept", "application/json");

        foreach (var (name, value) in config.Upstream.Headers)
        {
            if (!request.Headers.TryAddWithoutValidation(name, value))
            {
                request.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        var apiKey = config.Upstream.ApiKey.Length > 0
            ? config.Upstream.ApiKey
            : TokenFromHeader(authorizationHeader);

        if (apiKey.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("authorization", $"Bearer {apiKey}");
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, config.Upstream.TimeoutSeconds)));

        try
        {
            return await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"请求上游 {url} 失败: 超时（{Math.Max(1, config.Upstream.TimeoutSeconds)} 秒）");
        }
        catch (HttpRequestException error)
        {
            throw new HttpRequestException($"请求上游 {url} 失败: {error.Message}", error);
        }
    }

    private static string TokenFromHeader(string? header)
    {
        if (string.IsNullOrEmpty(header))
        {
            return "";
        }

        var value = header.Trim();
        return value.StartsWith("bearer ", StringComparison.OrdinalIgnoreCase)
            ? value["bearer ".Length..].Trim()
            : value;
    }
}
