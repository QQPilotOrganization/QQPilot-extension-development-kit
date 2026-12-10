using QQPilot.ExtensionKit;

var config = ConfigLoader.Load();
var app = AppBuilder.CreateApp(config);

Console.WriteLine($"[qqpilot] 监听 http://{config.Host}:{config.Port}");
Console.WriteLine($"[qqpilot] 上游 {config.Upstream.Server}");
Console.WriteLine($"[qqpilot] QQPilot 的“服务器”填 http://{config.Host}:{config.Port}/v1");

await app.RunAsync();
