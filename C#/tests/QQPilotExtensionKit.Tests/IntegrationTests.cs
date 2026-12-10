using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QQPilot.ExtensionKit;
using Xunit;

namespace QQPilot.ExtensionKit.Tests;

public class IntegrationTests
{
    private const string MessageA = "[time]\n11-25 23:03:42 \n\n [username] \n A \n\n [content] \n 你好\n";

    [Fact]
    public async Task Auth_Forward_And_Reply()
    {
        var forwarded = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var mock = CreateMockUpstream(forwarded);
        await mock.StartAsync();
        var upstreamAddress = GetAddress(mock);

        var config = TestConfig(upstreamAddress, "secret");
        await using var app = AppBuilder.CreateApp(config);
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(GetAddress(app)) };

        var unauthorized = await client.PostAsync(
            "/v1/chat/completions",
            new StringContent("{\"messages\":[]}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = new StringContent(new JsonObject
            {
                ["model"] = "gpt-test",
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "user", ["content"] = MessageA },
                },
            }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("authorization", "Bearer secret");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var data = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        Assert.Equal("收到", data["choices"]![0]!["message"]!["content"]!.GetValue<string>());

        var body = await forwarded.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("gpt-test", body["model"]!.GetValue<string>());
        Assert.Equal("user", body["messages"]![0]!["role"]!.GetValue<string>());
    }

    [Fact]
    public async Task UpstreamFailure_Returns502()
    {
        await using var app = AppBuilder.CreateApp(TestConfig("http://127.0.0.1:1"));
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(GetAddress(app)) };
        var response = await client.PostAsync(
            "/v1/chat/completions",
            new StringContent(new JsonObject
            {
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "user", ["content"] = MessageA },
                },
            }.ToJsonString(), Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        var data = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        Assert.Equal("qqpilot_extension_error", data["error"]!["type"]!.GetValue<string>());
    }

    private static QQPilotConfig TestConfig(string upstream, string token = "") => new()
    {
        Host = "127.0.0.1",
        Port = 0,
        Token = token,
        Upstream = new UpstreamConfig
        {
            Server = upstream,
            ApiKey = "",
            Model = "",
            TimeoutSeconds = 10,
        },
    };

    private static WebApplication CreateMockUpstream(TaskCompletionSource<JsonObject> forwarded)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));

        var app = builder.Build();
        app.MapPost("/{**path}", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var text = await reader.ReadToEndAsync();
            forwarded.TrySetResult(JsonNode.Parse(text)?.AsObject() ?? new JsonObject());

            return Results.Text("""
                {
                  "id": "chatcmpl-test",
                  "object": "chat.completion",
                  "created": 0,
                  "model": "mock",
                  "choices": [
                    {
                      "index": 0,
                      "message": { "role": "assistant", "content": "收到" },
                      "finish_reason": "stop"
                    }
                  ],
                  "usage": { "prompt_tokens": 1, "completion_tokens": 1, "total_tokens": 2 }
                }
                """, "application/json");
        });

        return app;
    }

    private static string GetAddress(WebApplication app)
    {
        var feature = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        var address = feature?.Addresses.FirstOrDefault();
        return address ?? throw new InvalidOperationException("没有拿到 Kestrel 监听地址。");
    }
}
