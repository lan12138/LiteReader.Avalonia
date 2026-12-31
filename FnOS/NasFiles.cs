using System.Runtime.InteropServices;
using System.Text;
using LiteReader.Models;
using Microsoft.Win32.SafeHandles;

namespace LiteReader.FnOS;

/// <summary>目录授权属于应用，具体操作还须检查当前登录账号及应用进程的实际权限。</summary>
internal sealed class NasFiles(uint uid, IReadOnlySet<string> fileTypes)
{
    private readonly FnApi api = new(uid);
    private const int PageSize = 128;
    private static readonly object FileGate = new();
    private static Workspace.Failure Denied() =>
        new(403, "没有访问权限，文件已移动或授权已撤销。请检查飞牛授权目录并刷新。");

    // 路径来自系统的选择器或文件入口。不要用 GetFullPath 把越界路径归一化成合法路径。
    private static bool ValidName(string name) => name.Length > 0 && name[0] is not ('.' or '@')
        && !name.Contains('\\') && !name.Any(char.IsControl) && Encoding.UTF8.GetByteCount(name) <= 255;

    internal static bool Valid(string path)
    {
        if (path.Length is < 7 or > 4095 || !path.StartsWith("/vol", StringComparison.Ordinal)) return false;
        int slash = path.IndexOf('/', 4);
        if (slash <= 4 || !path[4..slash].All(char.IsAsciiDigit)) return false;
        return path[(slash + 1)..].Split('/').All(ValidName);
    }

    private static void CheckPath(string path)
    {
        if (!Valid(path)) throw new Workspace.Failure(400, "请选择有效的飞牛文件或文件夹。");
    }

    private static bool Under(string path, string root) => path.StartsWith(root + "/", StringComparison.Ordinal);

    internal async Task<string[]> Roots(CancellationToken ct)
    {
        string[] roots = await api.Roots(ct);
        var allowed = await api.Readable(roots, ct);
        return roots.Where(path => allowed.ContainsKey(path) && CanList(path)).ToArray();
    }

    private static bool CanList(string path)
    {
        try
        {
            using var dir = Open(path, directory: true);
            return true;
        }
        catch (Workspace.Failure) { return false; }
    }

    internal async Task<object> Folder(string path, int offset, CancellationToken ct)
    {
        CheckPath(path);
        if (offset < 0 || offset > 1_000_000) throw new Workspace.Failure(400, "无效的列表位置。");
        string[] roots = await api.Roots(ct);
        if (!roots.Any(root => path == root || Under(path, root)) ||
            !(await api.Readable([path], ct)).ContainsKey(path)) throw Denied();

        string? parent = roots.Contains(path) ? null : Path.GetDirectoryName(path);
        using var handle = Open(path, directory: true);
        // 只枚举已打开的目录。顺序分页，不把整个超大目录加载到内存。
        var page = new DirectoryInfo(FdPath(handle)).EnumerateFileSystemInfos()
            .Where(item => ValidName(item.Name) && (item.Attributes & FileAttributes.ReparsePoint) == 0)
            .Skip(offset).Take(PageSize + 1).Select(item => (item.Name, Dir: item is DirectoryInfo)).ToList();
        int? next = page.Count > PageSize ? offset + PageSize : null;
        if (next != null) page.RemoveAt(PageSize);
        var allowed = await api.Readable(page.Select(item => path + "/" + item.Name), ct);
        var entries = page.Where(item => allowed.ContainsKey(path + "/" + item.Name))
            .OrderByDescending(item => item.Dir).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(item => new { name = item.Name, dir = item.Dir, writable = allowed[path + "/" + item.Name] })
            .ToArray();
        return new { path, parent, entries, next };
    }

    // 从文件管理器启动时系统可以只授权一个文件。该入口不扩大目录权限，也不授予写回权限。
    private async Task<bool> CheckFile(string path, bool entry, CancellationToken ct)
    {
        CheckPath(path);
        if (entry && !fileTypes.Contains(Path.GetExtension(path).TrimStart('.'))) throw Denied();
        bool inFolder = (await api.Roots(ct)).Any(root => Under(path, root));
        if (!inFolder && !entry) throw Denied();
        if (!(await api.Readable([path], ct)).TryGetValue(path, out bool writable)) throw Denied();
        return writable && inFolder;
    }

    internal async Task<(Workspace.Document Doc, byte[] Bytes)> Read(string path, bool entry, CancellationToken ct)
    {
        bool writable = await CheckFile(path, entry, ct);
        lock (FileGate)
        {
            using var file = Stream(path, false);
            var bytes = ReadBytes(file);
            var doc = Workspace.Parse(bytes, Path.GetFileName(path)) with
            {
                Path = path, Writable = writable && Access(FdPath(file.SafeFileHandle), 2) == 0
            };
            return (doc, bytes);
        }
    }

    internal async Task<Workspace.Document> Save(string path, string revision, byte[] utf8, bool convert, CancellationToken ct)
    {
        if (!await CheckFile(path, false, ct)) throw Denied();
        string text = Workspace.StrictUtf8.GetString(utf8);
        if (text.Contains('\0')) throw new Workspace.Failure(415, "仅支持文本文件。");
        lock (FileGate)
        {
            using var file = Stream(path, true);
            byte[] before = ReadBytes(file);
            var doc = Workspace.Parse(before, Path.GetFileName(path));
            if (doc.Revision != revision)
                throw new Workspace.Failure(409, "原文件已更改。编辑内容仍保留，请另存为新文档。");
            byte[] after;
            try
            {
                Encoding codec = DocumentModel.SaveEncoding(convert ? "UTF-8" : doc.Encoding, !convert && doc.Bom);
                int size = codec.Preamble.Length + codec.GetByteCount(text);
                if (size > Workspace.MaxBytes) throw Workspace.TooLarge();
                after = new byte[size];
                codec.Preamble.CopyTo(after);
                codec.GetBytes(text.AsSpan(), after.AsSpan(codec.Preamble.Length));
            }
            catch (EncoderFallbackException)
            {
                throw new Workspace.Failure(422, "GBK 无法表示新输入的部分字符。转存为 UTF-8 吗？");
            }
            var saved = Workspace.Parse(after, doc.Name) with { Path = path };
            // 对原有文件描述符写回，保留文件所有者、ACL 和扩展属性。禁止替换/新建其他路径。
            try { Write(file, after); }
            catch (IOException)
            {
                try { Write(file, before); }
                catch (IOException) { throw new Workspace.Failure(500, "无法恢复原文件，请保留当前内容并立即检查磁盘。"); }
                throw new Workspace.Failure(500, "写入失败，已恢复原文件。请检查存储空间。");
            }
            return saved;
        }
    }

    private static void Write(FileStream file, byte[] data)
    {
        file.Position = 0;
        file.Write(data);
        file.SetLength(data.Length);
        file.Flush(true);
    }

    private static byte[] ReadBytes(FileStream file)
    {
        long size = file.Length;
        if (size > Workspace.MaxBytes) throw Workspace.TooLarge();
        byte[] data = new byte[(int)size];
        file.ReadExactly(data);
        if (file.Length != size) throw new Workspace.Failure(409, "文件正在变更，请刷新后再打开。");
        return data;
    }

    // Linux openat 逐级拒绝符号链接。最终检查和读写使用同一个句柄，避免检查后路径被替换。
    private const int DirectoryFlag = 0x10000, NoFollow = 0x20000, CloseOnExec = 0x80000,
        PathOnly = 0x200000, NonBlock = 0x800, ReadWrite = 2;
    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAt(int parent, string name, int flags);
    [DllImport("libc", EntryPoint = "access")]
    private static extern int Access(string path, int mode);
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct FileStat
    {
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(28)] internal ushort Mode;
    }
    [DllImport("libc", EntryPoint = "statx")]
    private static extern int Statx(SafeFileHandle fd, string path, int flags, uint mask, out FileStat stat);

    private static string FdPath(SafeFileHandle handle) => "/proc/self/fd/" + handle.DangerousGetHandle();

    private static SafeFileHandle Open(string path, bool directory = false, bool write = false)
    {
        string[] parts = path[1..].Split('/');
        SafeFileHandle? current = null;
        try
        {
            for (int i = 0; i < parts.Length; i++)
            {
                int flags = i < parts.Length - 1 ? DirectoryFlag | PathOnly :
                    directory ? DirectoryFlag : NonBlock | (write ? ReadWrite : 0);
                int fd = OpenAt(current is null ? -100 : (int)current.DangerousGetHandle(),
                    i == 0 ? "/" + parts[i] : parts[i], flags | CloseOnExec | NoFollow);
                if (fd < 0) throw Denied();
                current?.Dispose();
                current = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
            }
            if (!directory && (Statx(current!, "", 0x1000, 5, out var st) != 0 ||
                (st.Mode & 0xf000) != 0x8000 || st.Links != 1))
                throw new Workspace.Failure(403, "只能打开普通文件，暂不支持链接或特殊文件。");
            return current!;
        }
        catch { current?.Dispose(); throw; }
    }

    private static FileStream Stream(string path, bool write)
    {
        var handle = Open(path, write: write);
        try { return new FileStream(handle, write ? FileAccess.ReadWrite : FileAccess.Read, bufferSize: 1); }
        catch { handle.Dispose(); throw; }
    }
}
