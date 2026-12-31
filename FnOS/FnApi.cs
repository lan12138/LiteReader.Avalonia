using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;

namespace LiteReader.FnOS;

/// <summary>飞牛开放 API 只通过系统本地套接字访问，用户身份取自已认证的网关请求。</summary>
internal sealed class FnApi(uint uid)
{
    private const string SocketPath = "/var/run/trim_open_gateway_apiscope.socket";
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectCallback = async (_, ct) =>
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(SocketPath), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }
    }) { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 4 * 1024 * 1024 };

    private static Workspace.Failure Unavailable() =>
        new(503, "无法读取飞牛授权，请在应用设置中检查文件权限后刷新。");

    private static async Task<JsonElement> Call(string req, object data, CancellationToken ct)
    {
        string? key = Environment.GetEnvironmentVariable("TRIM_API_TOKEN");
        if (string.IsNullOrWhiteSpace(key)) throw Unavailable();
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost/api/v1/trimapp")
        {
            Content = JsonContent.Create(new { req, reqId = Guid.NewGuid().ToString("N"), appName = "litereader", data })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await Client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) throw Unavailable();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            if (doc.RootElement.GetProperty("code").GetInt32() != 0) throw Unavailable();
            return doc.RootElement.GetProperty("data").Clone();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw Unavailable();
        }
    }

    private async Task<string[]> Folders(bool personal, CancellationToken ct)
    {
        var result = personal
            ? await Call("trim.file.getUserAccessibleFolders", new { uid }, ct)
            : await Call("trim.file.getSharedAccessibleFolders", new { }, ct);
        if (result.ValueKind == JsonValueKind.Null || !result.TryGetProperty("paths", out var paths) ||
            paths.ValueKind == JsonValueKind.Null) return [];
        return paths.EnumerateArray().Select(p => (p.GetString() ?? "").TrimEnd('/')).Where(NasFiles.Valid).ToArray();
    }

    internal async Task<string[]> Roots(CancellationToken ct)
    {
        // 两类授权可以独立关闭。任何调用失败均不推断或复用过期授权。
        string[]? mine = null, shared = null;
        try { mine = await Folders(true, ct); } catch (Workspace.Failure) { }
        try { shared = await Folders(false, ct); } catch (Workspace.Failure) { }
        if (mine == null && shared == null) throw Unavailable();
        return (mine ?? []).Concat(shared ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    internal async Task<Dictionary<string, bool>> Readable(IEnumerable<string> paths, CancellationToken ct)
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var group in paths.Chunk(64))
        {
            var data = await Call("trim.file.checkUserACL", new { uid, path = group }, ct);
            if (data.ValueKind != JsonValueKind.Array) throw Unavailable();
            foreach (var row in data.EnumerateArray())
            {
                string? path = row.GetProperty("path").GetString();
                if (path != null && group.Contains(path, StringComparer.Ordinal)
                    && row.GetProperty("readable").ValueKind == JsonValueKind.True)
                    result[path] = row.TryGetProperty("writable", out var w) && w.ValueKind == JsonValueKind.True;
            }
        }
        return result;
    }
}
