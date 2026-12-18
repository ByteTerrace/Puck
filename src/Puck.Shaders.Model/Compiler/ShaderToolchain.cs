using Puck.Abstractions;
using System.Text;
using Puck.Assets;

namespace Puck.Shaders;

/// <summary>Resolves shader tools from a caller-selected directory, a caller-selected <c>dxc</c> executable, or the
/// shared executable discovery (PATH, tool-location overrides and installed toolchains).</summary>
public sealed class ShaderToolchain {
    private readonly Lock m_identityGate = new();
    private readonly string? m_dxc;
    private readonly bool m_none;

    private IdentityReading? m_identity;

    /// <summary>Initializes a toolchain that finds its tools in <paramref name="directory"/>, or on the process search
    /// path and installed toolchain locations when it is <see langword="null"/> or empty.</summary>
    /// <param name="directory">The directory holding the tools, or <see langword="null"/>.</param>
    public ShaderToolchain(string? directory = null)
        : this(
        directory: (string.IsNullOrWhiteSpace(value: directory) ? null : Path.GetFullPath(path: directory)),
        dxc: null
    ) { }

    /// <summary>Gets the toolchain that finds no tool, whatever the machine holds: a compiler over it compiles nothing and
    /// answers from its cache alone, keyed as a machine with no <c>dxc</c> keys it. A player build compiles under it, so
    /// a <c>dxc</c> a person's machine happens to hold (a developer's PATH or <c>PUCK_DXC_BIN</c>) never compiles on the
    /// device and never keys the shipped variants out of reach.</summary>
    public static ShaderToolchain None { get; } = new(directory: null, dxc: null, none: true);

    // A named executable resolves on PATH unless the command itself specifies a directory.
    private ShaderToolchain(string? directory, string? dxc, bool none = false) {
        m_none = none;
        m_dxc = (((dxc is null) || (dxc.IndexOfAny(anyOf: ['/', '\\']) < 0)) ? dxc : Path.GetFullPath(path: dxc));
        Directory = (((m_dxc is null) || !Path.IsPathRooted(path: m_dxc)) ? directory : Path.GetDirectoryName(path: m_dxc));
    }

    /// <summary>Returns the toolchain a build's <c>DxcCommand</c> names: a bare tool name (<c>dxc</c>) resolves on the
    /// process search path, preserving the requested name, and anything holding a directory separator is the
    /// <c>dxc</c> executable itself, whatever its file name.</summary>
    /// <param name="command">The command, such as <c>dxc</c> or <c>/opt/dxc/bin/dxc</c>.</param>
    /// <returns>The toolchain.</returns>
    public static ShaderToolchain OfCommand(string? command) {
        if (
            string.IsNullOrWhiteSpace(value: command) ||
            string.Equals(a: command, b: ShaderCompiler.DxcTool, comparisonType: StringComparison.Ordinal)
        ) {
            return new ShaderToolchain();
        }

        return new ShaderToolchain(directory: null, dxc: command);
    }

    /// <summary>Gets the directory the tools resolve in, or <see langword="null"/> for the process search path.</summary>
    public string? Directory { get; }
    /// <summary>Gets the identity every cache key includes: the content of the <c>dxc</c> executable and of the compiler
    /// and validator libraries found in the standard toolchain locations (<c>dxcompiler</c> and <c>dxil</c>), each by its file name and SHA-256, read
    /// without running the tool. Nothing about where the toolchain is installed or when its files were written enters
    /// it, so a cache restored onto another machine or extracted afresh is a hit for the same toolchain. A <c>dxc</c>
    /// that cannot be found has an identity of its own, under which nothing is ever compiled.</summary>
    /// <remarks>
    /// <para>The library search covers colocated releases and Windows system/PATH locations. Native-loader
    /// overrides such as <c>LD_LIBRARY_PATH</c> and <c>DXC_DXIL_DLL_PATH</c> are not resolved here.</para>
    /// <para>The files are hashed once per toolchain instance, which a compiler holds for its process's lifetime, so a
    /// build keys every output under one reading of the toolchain. Every read locates the files again and compares each
    /// one's path, length, last write time and creation time with that reading, hashing afresh when any differs, so a
    /// tool or library replaced under a running compiler keys its next compile afresh and the compiler's check that the
    /// toolchain did not change during a compile still holds. A replacement within one process that keeps all four is
    /// not seen until a new toolchain instance, such as the next build's process, reads the bytes.</para>
    /// </remarks>
    /// <exception cref="IOException">A toolchain file exists but cannot be read; the message names it.</exception>
    public string Identity {
        get {
            // The dxc a compile runs (Resolve): the named executable, the one in Directory, or the one on the search path.
            var dxc = Locate(name: ShaderCompiler.DxcTool);

            if ((dxc is null) || !File.Exists(path: dxc)) {
                return ShaderSourceClosure.HashOf(text: "dxc|absent");
            }

            var files = FilesOf(dxc: dxc).Select(selector: StampOf).ToArray();
            var memo = Volatile.Read(location: ref m_identity);

            if ((memo is not null) && memo.Files.AsSpan().SequenceEqual(other: files)) {
                return memo.Identity;
            }

            lock (m_identityGate) {
                memo = m_identity;
                if ((memo is not null) && memo.Files.AsSpan().SequenceEqual(other: files)) {
                    return memo.Identity;
                }

                var builder = new StringBuilder();

                foreach (var file in files) {
                    builder.Append(value: Path.GetFileName(path: file.Path).ToLowerInvariant()).Append(value: '|').Append(value: HashOf(path: file.Path)).Append(value: '\n');
                }

                memo = new IdentityReading(Files: files, Identity: ShaderSourceClosure.HashOf(text: builder.ToString()));
                Volatile.Write(location: ref m_identity, value: memo);

                return memo.Identity;
            }
        }
    }

    // One reading of the toolchain: the identity hashed from its files, and each file's metadata when it was read.
    private sealed record IdentityReading(FileStamp[] Files, string Identity);
    // What a stat of a toolchain file reports, which a replacement almost always moves: a stand-in for its content
    // between two hashes in one process, never a substitute for them across processes.
    private readonly record struct FileStamp(string Path, long Length, DateTime LastWriteUtc, DateTime CreationUtc);

    private static FileStamp StampOf(string path) {
        var info = new FileInfo(fileName: path);

        return (info.Exists
            ? new FileStamp(CreationUtc: info.CreationTimeUtc, LastWriteUtc: info.LastWriteTimeUtc, Length: info.Length, Path: path)
            : new FileStamp(CreationUtc: default, LastWriteUtc: default, Length: -1, Path: path));
    }
    // Standard release locations: the executable, then compiler and validator libraries beside it or in the sibling
    // lib directory, plus the Windows system directory and PATH. Other native-loader search rules are not modeled.
    private static IEnumerable<string> FilesOf(string dxc) {
        yield return dxc;

        var directory = (Path.GetDirectoryName(path: Path.GetFullPath(path: dxc)) ?? string.Empty);
        string[] libraries = (OperatingSystem.IsWindows()
            ? ["dxcompiler.dll", "dxil.dll"]
            : (OperatingSystem.IsMacOS() ? ["libdxcompiler.dylib", "libdxil.dylib"] : ["libdxcompiler.so", "libdxil.so"]));

        foreach (var library in libraries) {
            var found = LibraryCandidates(directory: directory).Select(selector: candidate => Path.Combine(path1: candidate, path2: library)).FirstOrDefault(predicate: File.Exists);

            if (found is not null) {
                yield return found;
            }
        }
    }
    private static IEnumerable<string> LibraryCandidates(string directory) {
        yield return directory;
        if (!OperatingSystem.IsWindows()) {
            yield return Path.Combine(path1: directory, path2: "..", path3: "lib");
            yield break;
        }
        yield return Environment.SystemDirectory;
        foreach (var entry in (Environment.GetEnvironmentVariable(variable: "PATH") ?? string.Empty).Split(options: StringSplitOptions.RemoveEmptyEntries, separator: Path.PathSeparator)) {
            yield return entry;
        }
    }
    // The identity is the bytes: replacing a tool or library can preserve its length and its times, so a new reading
    // hashes every file, and each file is stamped before it is hashed, so a replacement between the two reads again.
    private static string HashOf(string path) {
        try {
            using var stream = new FileStream(access: FileAccess.Read, bufferSize: 81920, mode: FileMode.Open, options: FileOptions.SequentialScan, path: path, share: FileShare.Read | FileShare.Delete);

            return ContentPin.Compute(content: stream).Hex;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            throw new IOException(message: $"The shader toolchain file '{path}' cannot be read: {exception.Message}", innerException: exception);
        }
    }
    private static string? LocateExecutable(string name, string? directory = null) {
        try { return ChildProcess.FindExecutable(directory: directory, name: name); } catch (FileNotFoundException) { return null; }
    }
    private bool IsDxc(string name) =>
        ((m_dxc is not null) && (string.Equals(a: name, b: ShaderCompiler.DxcTool, comparisonType: StringComparison.OrdinalIgnoreCase) || string.Equals(a: name, b: (ShaderCompiler.DxcTool + ".exe"), comparisonType: StringComparison.OrdinalIgnoreCase)));

    /// <summary>Finds a tool's full path: the named <c>dxc</c> executable when the toolchain names one, in
    /// <see cref="Directory"/> when one is set, otherwise through <see cref="ChildProcess.FindExecutable"/>.</summary>
    /// <param name="name">The tool's file name, with or without the <c>.exe</c> extension.</param>
    /// <returns>The tool's full path, or <see langword="null"/> when it is not found.</returns>
    public string? Locate(string name) {
        if (m_none) { return null; }
        if (IsDxc(name: name)) {
            return ((Directory is null) ? LocateExecutable(name: m_dxc!) : (File.Exists(path: m_dxc) ? m_dxc : null));
        }

        return ((Directory is null)
            ? LocateExecutable(name: name)
            : LocateExecutable(name: name, directory: Directory)
        );
    }
    /// <summary>Returns the executable to run for a tool: the named <c>dxc</c> executable when the toolchain names one,
    /// its full path from shared discovery, otherwise its full path inside the directory.</summary>
    /// <param name="name">The tool's file name, with or without the <c>.exe</c> extension.</param>
    /// <returns>The full path to run.</returns>
    /// <exception cref="ShaderToolMissingException">The tool cannot be found in the selected locations.</exception>
    public string Resolve(string name) {
        var found = Locate(name: name);

        if (found is not null) { return found; }
        throw new ShaderToolMissingException(
            tool: name,
            directory: Directory
        );
    }
}
