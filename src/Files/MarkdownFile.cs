using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Zhiyu;

public record FileSnapshot(string Text, string Version, bool ReadOnly);
public class FileConflictException(string message = "文件已在其他位置更改，请重新读取后再保存。") : IOException(message);

/// <summary>Edits existing Markdown files only. Handles are scoped to one read or one save.</summary>
public sealed class MarkdownFile
{
    private readonly string _path;
    private static readonly Encoding[] BomEncodings = [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true)
    ];
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Gbk = CodePagesEncodingProvider.Instance.GetEncoding(936,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    public MarkdownFile(string absolutePath)
    {
        if (!Path.IsPathFullyQualified(absolutePath) || !Path.GetExtension(absolutePath).Equals(".md", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("只允许编辑已有的 Markdown 文件。");
        _path = Path.GetFullPath(absolutePath);
    }

    // Windows file identity distinguishes replacement by another editor even if length and dates match.
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoByHandle
    {
        public uint Attributes;
        public FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoByHandle info);

    private static string Identity(FileStream file)
    {
        if (!OperatingSystem.IsWindows()) return File.GetCreationTimeUtc(file.SafeFileHandle).Ticks.ToString();
        if (!GetFileInformationByHandle(file.SafeFileHandle, out var info))
            throw new IOException("无法验证文件标识。", new System.ComponentModel.Win32Exception());
        return $"{info.Volume:X8}{info.IndexHigh:X8}{info.IndexLow:X8}";
    }

    private static (Encoding Encoding, string Text) Decode(byte[] bytes)
    {
        foreach (var encoding in BomEncodings)
            if (bytes.AsSpan().StartsWith(encoding.Preamble))
                return (encoding, encoding.GetString(bytes.AsSpan(encoding.Preamble.Length)));
        try { return (Utf8, Utf8.GetString(bytes)); }
        catch (DecoderFallbackException) { return (Gbk, Gbk.GetString(bytes)); }
    }

    private FileStream Open()
    {
        var attr = LocalFiles.CheckAbsolute(_path);
        if (attr.HasFlag(FileAttributes.Directory)) throw new IOException("Markdown 文件已被替换为目录。");
        return new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
    }

    private static (FileSnapshot Snapshot, Encoding Encoding) Snapshot(FileStream file, string? expected = null)
    {
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        bool readOnly = File.GetAttributes(file.SafeFileHandle).HasFlag(FileAttributes.ReadOnly);
        var version = $"{Identity(file)}-{File.GetLastWriteTimeUtc(file.SafeFileHandle).Ticks}-{Convert.ToHexString(SHA256.HashData(bytes))}";
        if (expected != null && expected != version) throw new FileConflictException();
        var (encoding, text) = Decode(bytes);
        return (new FileSnapshot(text, version, readOnly), encoding);
    }

    public FileSnapshot Read()
    {
        using var stream = Open();
        return Snapshot(stream).Snapshot;
    }

    private static string PreserveNewlines(string text, string original)
    {
        // A browser textarea exposes LF even when the source uses CRLF or CR.
        var input = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (input == original.Replace("\r\n", "\n").Replace('\r', '\n')) return original;
        var first = original.AsSpan().IndexOfAny('\r', '\n');
        if (first < 0) return text;
        string separator = original[first] == '\n' ? "\n" : original.AsSpan(first).StartsWith("\r\n") ? "\r\n" : "\r";
        var result = new StringBuilder(input.Length);
        int from = 0, previous = 0;
        int at;
        while ((at = input.IndexOf('\n', from)) >= 0)
        {
            result.Append(input, from, at - from);
            var offset = original.AsSpan(previous).IndexOfAny('\r', '\n');
            if (offset >= 0)
            {
                previous += offset;
                var length = original.AsSpan(previous).StartsWith("\r\n") ? 2 : 1;
                result.Append(original, previous, length);
                previous += length;
            }
            else result.Append(separator);
            from = at + 1;
        }
        return result.Append(input, from, input.Length - from).ToString();
    }

    public FileSnapshot Save(string text, string expectedVersion)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrEmpty(expectedVersion);
        // Windows must allow DELETE sharing for ReplaceFile. Serialize participating editors across processes.
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_path.ToUpperInvariant())));
        using var gate = new Mutex(false, "Zhiyu-Markdown-" + name);
        try { if (!gate.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException("文件正在保存，请稍后再试。"); }
        catch (AbandonedMutexException) { /* Recheck the on-disk version below. */ }
        try { return SaveCore(text, expectedVersion); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileConflictException("文件已移动或删除，未保存任何更改。");
        }
        finally { gate.ReleaseMutex(); }
    }

    private FileSnapshot SaveCore(string text, string expectedVersion)
    {
        using var original = Open();
        var (before, encoding) = Snapshot(original, expectedVersion);
        var value = PreserveNewlines(text, before.Text);
        if (value == before.Text) return before;
        if (before.ReadOnly) throw new UnauthorizedAccessException("文档为只读，无法保存。");
        byte[] content;
        try { content = encoding.GetBytes(value); }
        catch (EncoderFallbackException) { throw new InvalidDataException($"原始编码 {encoding.WebName} 不支持输入的字符，原文件已保留。"); }

        var temp = Path.Combine(Path.GetDirectoryName(_path)!, $".zhiyu-{Guid.NewGuid():N}.tmp");
        using var writer = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        bool replaced = false;
        try
        {
            writer.Write(encoding.Preamble);
            writer.Write(content);
            writer.Flush(true);
            writer.Dispose();
            // Check the current name again, since an external editor may have renamed the original while staging.
            using var current = Open();
            if (Identity(current) != Identity(original)) throw new FileConflictException();
            File.Replace(temp, _path, null);
            replaced = true;
            return Read();
        }
        finally
        {
            if (!replaced)
            {
                writer.Dispose();
                File.Delete(temp);
            }
        }
    }
}
