using System.Security.Cryptography;
using System.Text;
using LiteReader.Models;

namespace LiteReader.FnOS;

/// <summary>私有文档只按当前账号及文件名访问。授权路径由 NasFiles 单独处理。</summary>
internal sealed class Workspace(string directory)
{
    internal const int MaxBytes = 8 * 1024 * 1024;
    internal static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly object FileGate = new();

    internal sealed record Document(string Name, string Text, string Encoding, bool Bom, string Eol,
        string Language, string Revision, bool Mixed, string? Path = null, bool Writable = true);
    internal sealed class Failure(int status, string message) : Exception(message)
    {
        public int Status { get; } = status;
    }

    private static bool IsName(string name)
        => name.Length is > 0 and <= 160 && name == name.Trim() && name[0] != '.'
           && name.IndexOfAny(['/', '\\', ':']) < 0 && !name.Any(char.IsControl)
           && Encoding.UTF8.GetByteCount(name) <= 240;

    private string FilePath(string name)
    {
        if (!IsName(name)) throw new Failure(400, "文件名不能为空、以点开头或包含路径。");
        var file = new FileInfo(Path.Combine(directory, name));
        if (file.LinkTarget is not null || Directory.Exists(file.FullName))
            throw new Failure(403, "不支持链接或目录。");
        if (file.Exists && file.Length > MaxBytes) throw TooLarge();
        return file.FullName;
    }

    internal static Failure TooLarge() => new(413, "单个文档上限为 8 MiB。");

    internal string[] Files()
    {
        lock (FileGate)
        {
            return new DirectoryInfo(directory).EnumerateFiles()
                .Where(f => IsName(f.Name) && f.LinkTarget is null)
                .OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.Name).ToArray();
        }
    }

    private static string Revision(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static Document ReadFile(string path, string name)
    {
        if (!File.Exists(path)) throw new Failure(404, "找不到文档，请刷新文件列表。");
        return Parse(File.ReadAllBytes(path), name);
    }

    internal static Document Parse(byte[] data, string name)
    {
        if (data.Length > MaxBytes) throw TooLarge();
        var (text, encoding, bom) = DocumentModel.Decode(data);
        if (text.Contains('\0')) throw new Failure(415, "仅支持文本文件。");
        // 桌面版为只读预览兼容损坏字节。网页编辑器必须拒绝无法原样往返的文件。
        Encoding codec = encoding switch
        {
            "UTF-16 LE" => Encoding.Unicode,
            "UTF-16 BE" => Encoding.BigEndianUnicode,
            "GBK" => Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
            _ => Encoding.UTF8,
        };
        int skip = bom ? codec.Preamble.Length : 0;
        try
        {
            if (!data.AsSpan(skip).SequenceEqual(codec.GetBytes(text)))
                throw new Failure(415, "无法无损识别编码，请先转换为 UTF-8。");
        }
        catch (EncoderFallbackException) { throw new Failure(415, "包含不支持的编码或二进制数据。"); }

        bool crlf = DocumentModel.DetectNewLine(text) == "\r\n";
        string normalized = crlf ? text.Replace("\r\n", "") : text;
        bool mixed = normalized.Contains('\r') || (crlf && normalized.Contains('\n'));
        return new(name, text, encoding, bom, crlf ? "CRLF" : "LF",
            LanguageDetect.DisplayName(LanguageDetect.FromPath(name)), Revision(data), mixed);
    }

    internal Document Read(string name)
    {
        lock (FileGate) return ReadFile(FilePath(name), name);
    }

    internal byte[] Download(string name)
    {
        lock (FileGate) return File.ReadAllBytes(FilePath(name));
    }

    internal Document Import(string name, byte[] data)
    {
        if (data.Length > MaxBytes) throw TooLarge();
        lock (FileGate)
        {
            string path = FilePath(name);
            if (File.Exists(path)) throw new Failure(409, "已存在同名文件，请使用其他文件名。");
            string temp = Path.Combine(directory, $".import-{Guid.NewGuid():N}");
            try
            {
                File.WriteAllBytes(temp, data);
                Document result = ReadFile(temp, name);
                File.Move(temp, path);
                return result;
            }
            finally { File.Delete(temp); }
        }
    }

    // 创建时 revision 为空。覆盖时必须与打开文档时的字节版本相同。
    internal Document Save(string name, string revision, byte[] utf8, bool convert)
    {
        string text = StrictUtf8.GetString(utf8);
        if (text.Contains('\0')) throw new Failure(415, "仅支持文本文件。");
        lock (FileGate)
        {
            string path = FilePath(name);
            var doc = new DocumentModel();
            if (File.Exists(path))
            {
                if (revision.Length == 0) throw new Failure(409, "已存在同名文件，请使用其他文件名。");
                if (revision != Revision(File.ReadAllBytes(path)))
                    throw new Failure(409, "文件已被修改。当前内容仍在编辑器中，请另存为新文件。");
                // 网页端按 Parse 校验过的文本编码写回，避免桌面 Markdown 编码探测改变原件。
                doc.Load(path, detectMarkdown: false);
            }
            else if (revision.Length != 0)
                throw new Failure(409, "文件已被移动。请另存为新文件。");

            doc.SetText(text);
            int size = (convert ? "UTF-8" : doc.EncodingName) switch
            {
                "UTF-16 LE" or "UTF-16 BE" => 2 + text.Length * 2,
                "GBK" => Encoding.GetEncoding(936).GetByteCount(text),
                _ => utf8.Length + (!convert && doc.HasBom ? 3 : 0),
            };
            if (size > MaxBytes) throw TooLarge();
            try { doc.Save(path, convertToUtf8: convert); }
            catch (EncoderFallbackException)
            {
                throw new Failure(422, "GBK 无法表示新输入的部分字符。转存为 UTF-8 吗？");
            }
            return ReadFile(path, name);
        }
    }

    // 在飞牛设备实际安装目录下的独立临时工作区验证，不读取用户文档。
    internal static void Check(string root)
    {
        string dir = Path.Combine(root, ".check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var probe = new Workspace(dir);
        const string name = "验证.sql";
        try
        {
            const string sample = "Begin\r\n  SELECT '飞牛'; -- end\r\nEND";
            var doc = probe.Import(name, Encoding.UTF8.GetPreamble().Concat(StrictUtf8.GetBytes(sample)).ToArray());
            if (doc.Text != sample || !doc.Bom || doc.Language != "SQL" || doc.Eol != "CRLF")
                throw new InvalidDataException("读取校验失败");
            var result = probe.Save(name, doc.Revision, StrictUtf8.GetBytes(sample + "😀"), false);
            var check = new DocumentModel();
            check.Load(probe.FilePath(name));
            if (check.Text != sample + "😀" || !check.HasBom || check.Text != result.Text ||
                !BracketMatcher.TryFind(check, 0, out var pair) || pair.BStart != sample.Length - 3 ||
                TextSearch.CountAll(check.Text, "select", false) != 1)
                throw new InvalidDataException("保存、着色或查找校验失败");
        }
        finally
        {
            File.Delete(Path.Combine(dir, name));
            Directory.Delete(dir);
        }
    }
}
