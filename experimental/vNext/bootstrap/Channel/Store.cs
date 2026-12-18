using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Puck.Formats;

namespace Puck.Channel;

/// <summary>What <see cref="Store.PutAsync"/> did with the bytes it was given.</summary>
public enum PutResult { Stored, Present, Mismatch }

/// <summary>
/// A content-addressed store on disk (spec/channel.md §4, spec/abi.md §5 fetch): objects/<hash> holds the bytes whose
/// SHA-256 is <hash>, and nothing else ever does. An object streams into tmp/ while it is hashed; it is kept only if
/// the hash equals its name, flushed to the disk (FlushFileBuffers on Windows, fsync on Linux), then renamed into
/// place, so a reader never sees a partial or wrong object. Small named records (a channel's head, a build
/// association, a report) are written the same way and renamed over their old file.
/// </summary>
public sealed class Store {
    readonly string objects;
    readonly string tmp;

    public Store(string root) {
        Root = Path.GetFullPath(root);
        objects = Path.Combine(Root, "objects");
        tmp = Path.Combine(Root, "tmp");
        CreateDirectory(objects);
        CreateDirectory(tmp);
    }

    public string Root { get; }

    public string PathOf(Digest name) => Path.Combine(objects, name.ToString());
    public bool Has(Digest name) => File.Exists(PathOf(name));
    public long? Length(Digest name) => File.Exists(PathOf(name)) ? new FileInfo(PathOf(name)).Length : null;
    public FileStream? Open(Digest name) => Has(name) ? new FileStream(PathOf(name), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16, FileOptions.Asynchronous) : null;
    public byte[]? Read(Digest name) => Has(name) ? File.ReadAllBytes(PathOf(name)) : null;

    /// <summary>Reads exactly <paramref name="length"/> bytes from <paramref name="source"/> and keeps them as
    /// <paramref name="name"/> only if they hash to it.</summary>
    public async Task<PutResult> PutAsync(Digest name, Stream source, long length, CancellationToken cancel = default) {
        var temporary = Path.Combine(tmp, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
        try {
            Digest got;
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous)) {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 16];
                for (var left = length; left > 0;) {
                    var n = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancel);
                    if (n == 0) {
                        throw new EndOfStreamException($"the object {name} ended after {length - left} of its {length} bytes");
                    }
                    hash.AppendData(buffer, 0, n);
                    await file.WriteAsync(buffer.AsMemory(0, n), cancel);
                    left -= n;
                }
                got = new Digest(hash.GetHashAndReset());
                file.Flush(flushToDisk: true);
            }
            if (got != name) {
                return PutResult.Mismatch;
            }
            return Install(temporary, PathOf(name), replace: false) ? PutResult.Stored : PutResult.Present;
        } finally {
            File.Delete(temporary);
        }
    }

    public Task<PutResult> PutAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancel = default) {
        var stream = new MemoryStream(bytes.ToArray(), writable: false);
        return PutAsync(Digest.Of(bytes.Span), stream, bytes.Length, cancel);
    }

    /// <summary>Writes a named record (relative to the root) by temporary file, flush and rename; with
    /// <paramref name="replace"/> false, an existing record is kept and false returned.</summary>
    public bool WriteRecord(string relative, ReadOnlySpan<byte> bytes, bool replace) {
        var path = Path.Combine(Root, relative);
        CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = Path.Combine(tmp, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
        try {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            return Install(temporary, path, replace);
        } finally {
            File.Delete(temporary);
        }
    }

    bool Install(string temporary, string path, bool replace) {
        try {
            File.Move(temporary, path, replace);
        } catch (IOException) when (!replace && File.Exists(path)) {
            // Another writer may have installed the name but not flushed it yet.
            SyncDirectory(Path.GetDirectoryName(path)!);
            return false;
        }
        // Outside the catch: a failed flush must never look like an existing object.
        SyncDirectory(Path.GetDirectoryName(path)!);
        SyncDirectory(tmp);
        return true;
    }

    static void CreateDirectory(string path) {
        if (!OperatingSystem.IsLinux() || Directory.Exists(path)) {
            Directory.CreateDirectory(path);
            return;
        }
        // Make newly created parents durable too, including reports/<channel> on its first write.
        var parent = Directory.GetParent(path)!.FullName;
        CreateDirectory(parent);
        Directory.CreateDirectory(path);
        SyncDirectory(parent);
    }

    // Linux fsync(2): flushing a file does not persist its directory entry.
    static void SyncDirectory(string path) {
        if (!OperatingSystem.IsLinux()) {
            return;
        }
        const int DirectoryOnly = 0x10000, CloseOnExec = 0x80000; // Linux x86-64, O_RDONLY is zero
        var fd = open(path, DirectoryOnly | CloseOnExec);
        if (fd < 0) {
            throw Error("open", path);
        }
        try {
            while (fsync(fd) != 0) {
                if (Marshal.GetLastPInvokeError() != 4) { // EINTR
                    throw Error("fsync", path);
                }
            }
        } finally {
            close(fd);
        }

        static IOException Error(string call, string path) {
            var cause = new Win32Exception(Marshal.GetLastPInvokeError());
            return new IOException($"{call} of directory '{path}' failed: {cause.Message}", cause);
        }
    }

    [DllImport("libc", SetLastError = true)]
    static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", SetLastError = true)]
    static extern int fsync(int fd);
    [DllImport("libc")]
    static extern int close(int fd);

    public byte[]? ReadRecord(string relative) {
        var path = Path.Combine(Root, relative);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    public IEnumerable<string> Records(string relativeDirectory) {
        var dir = Path.Combine(Root, relativeDirectory);
        return Directory.Exists(dir) ? Directory.GetFiles(dir).Select(f => Path.GetFileName(f)) : [];
    }
}
