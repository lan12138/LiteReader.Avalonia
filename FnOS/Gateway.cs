using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LiteReader.FnOS;

internal static class Gateway
{
    private const string Prefix = "/app/litereader";
    private static readonly Dictionary<string, string> Assets = new()
    {
        ["index.html"] = "text/html; charset=utf-8",
        ["app.css"] = "text/css; charset=utf-8",
        ["app.js"] = "text/javascript; charset=utf-8",
        ["icon.png"] = "image/png",
        ["licenses.txt"] = "text/plain; charset=utf-8",
    };

    private static string AppDirectory(string variable)
    {
        string? path = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            throw new InvalidOperationException($"缺少飞牛应用目录 {variable}");
        return path;
    }

    public static async Task<int> RunAsync()
    {
        if (!OperatingSystem.IsLinux()) return 1;
        string app = AppDirectory("TRIM_APPDEST");
        string root = AppDirectory("TRIM_PKGVAR");
        string socket = Path.Combine(app, "app.sock");
        string web = Path.Combine(app, "www");
        // 与应用中心注册的文件扩展名保持同一来源。
        using var ui = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(app, "ui", "config")));
        var fileTypes = ui.RootElement.GetProperty(".url").GetProperty("litereader.main").GetProperty("fileTypes")
            .EnumerateArray().Select(entry => entry.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Assets.Keys)
            if (!File.Exists(Path.Combine(web, name))) throw new FileNotFoundException("网页资源缺失", name);
        Workspace.Check(root);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = Workspace.MaxBytes * 3;
            options.Limits.MaxConcurrentConnections = 32;
            options.ListenUnixSocket(socket, listener => listener.Protocols = HttpProtocols.Http1);
        });
        await using var host = builder.Build();
        host.Run(async context =>
        {
            var res = context.Response;
            res.Headers.CacheControl = "no-store";
            res.Headers.XContentTypeOptions = "nosniff";
            res.Headers["Referrer-Policy"] = "no-referrer";
            res.Headers.ContentSecurityPolicy = "default-src 'self'; object-src 'none'; base-uri 'none'; " +
                "frame-ancestors 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; form-action 'self'";
            try
            {
                var result = await Route(context.Request, web, root, fileTypes, context.RequestAborted);
                await result.ExecuteAsync(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (Exception ex) when (!res.HasStarted)
            {
                var (status, error) = ex switch
                {
                    Workspace.Failure failure => (failure.Status, failure.Message),
                    Microsoft.AspNetCore.Http.BadHttpRequestException bad => (bad.StatusCode, "请求过大或格式不正确。"),
                    DecoderFallbackException => (400, "内容不是有效的 UTF-8 文本。"),
                    FileNotFoundException => (404, "文档不存在。"),
                    UnauthorizedAccessException => (403, "无权限访问该文档。"),
                    _ => (500, "操作失败，请检查可用空间和应用权限。"),
                };
                if (status == 500) Console.Error.WriteLine($"工作区错误 {ex.GetType().Name}");
                res.StatusCode = status;
                await res.WriteAsJsonAsync(new { error });
            }
        });
        await host.StartAsync();
        Console.WriteLine("LiteReader 就绪，文档往返、查找与 SQL 配对自检通过。");
        await host.WaitForShutdownAsync();
        return 0;
    }

    private static async Task<IResult> Route(HttpRequest request, string web, string root,
        IReadOnlySet<string> fileTypes, CancellationToken token)
    {
        // 仅信任飞牛统一网关转发的身份。没有独立 TCP 监听地址。
        if (!uint.TryParse(request.Headers["X-Trim-Userid"].ToString(), NumberStyles.None,
                CultureInfo.InvariantCulture, out uint uid) || uid == 0)
            return Results.Unauthorized();
        if (!request.Path.StartsWithSegments(Prefix, out var suffix)) return Results.NotFound();
        string route = suffix.Value ?? "";
        if (HttpMethods.IsGet(request.Method))
        {
            string asset = route is "" or "/" or "/callback.html" ? "index.html" : route[1..];
            if (Assets.TryGetValue(asset, out string? type))
                return Results.File(Path.Combine(web, asset), type);
        }
        if (!route.StartsWith("/api/", StringComparison.Ordinal)) return Results.NotFound();
        if (request.Headers["X-LiteReader"].ToString() != "1" ||
            request.Headers["Sec-Fetch-Site"].ToString() == "cross-site") return Results.StatusCode(403);

        string dir = Path.Combine(root, "documents", uid.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        var workspace = new Workspace(dir);
        var nas = new NasFiles(uid, fileTypes);
        string name = request.Query["name"].ToString();
        switch (request.Method, route)
        {
            case ("GET", "/api/roots"):
                return Results.Json(new { paths = await nas.Roots(token) });
            case ("GET", "/api/folder"):
                int offset = 0;
                if (request.Query.ContainsKey("offset") && !int.TryParse(request.Query["offset"],
                    NumberStyles.None, CultureInfo.InvariantCulture, out offset))
                    throw new Workspace.Failure(400, "无效的列表位置。");
                return Results.Json(await nas.Folder(name, offset, token));
            case ("GET", "/api/nas/file"):
            case ("GET", "/api/nas/download"):
                var file = await nas.Read(name, request.Query["entry"] == "1", token);
                return route == "/api/nas/file" ? Results.Json(file.Doc)
                    : Results.File(file.Bytes, "application/octet-stream", file.Doc.Name);
            case ("POST", "/api/nas/save"):
                return Results.Json(await nas.Save(name, request.Headers["X-Revision"].ToString(),
                    await ReadBody(request, Workspace.MaxBytes * 3, token), request.Query["utf8"] == "1", token));
            case ("GET", "/api/files"):
                return Results.Json(new { files = workspace.Files(), version = Environment.GetEnvironmentVariable("TRIM_APPVER") });
            case ("GET", "/api/document"):
                return Results.Json(workspace.Read(name));
            case ("GET", "/api/download"):
                return Results.File(workspace.Download(name), "application/octet-stream", name);
            case ("POST", "/api/import"):
                return Results.Json(workspace.Import(name, await ReadBody(request, Workspace.MaxBytes, token)));
            case ("POST", "/api/save"):
                return Results.Json(workspace.Save(name, request.Headers["X-Revision"].ToString(),
                    await ReadBody(request, Workspace.MaxBytes * 3, token), request.Query["utf8"] == "1"));
            default:
                return Results.NotFound();
        }
    }

    private static async Task<byte[]> ReadBody(HttpRequest request, int limit, CancellationToken token)
    {
        if (request.ContentLength > limit) throw Workspace.TooLarge();
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[64 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, token)) > 0)
        {
            if (buffer.Length + read > limit) throw Workspace.TooLarge();
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
