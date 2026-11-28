using KahveCards.Server;

public partial class Program
{
    public static bool Quiet;

    public static async Task<int> Main(string[] args)
    {
        if (args.Contains("--selftest")) return await SelfTest.Run();

        string port = Environment.GetEnvironmentVariable("PORT") ?? "5080";
        var app = BuildApp(args, port);
        Console.WriteLine($"Kahve Cards sunucusu: http://0.0.0.0:{port}  (WebSocket: /ws)");
        await app.RunAsync();
        return 0;
    }

    public static WebApplication BuildApp(string[] args, string port)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

        app.MapGet("/", () => "Kahve Cards sunucusu çalışıyor");
        app.MapGet("/health", () => Results.Json(new { ok = true, waiting = Lobby.WaitingCount, finished = Table.TablesFinished }));
        app.Map("/ws", async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            var conn = new Conn(ws);
            await conn.ReceiveLoop(m => Lobby.Handle(conn, m));
            Lobby.Leave(conn);
        });
        return app;
    }
}
