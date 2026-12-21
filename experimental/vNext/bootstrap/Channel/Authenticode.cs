using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Channel;

/// <summary>
/// Stores Windows Authenticode signing settings loaded from a configuration file.
/// </summary>
/// <remarks>
/// Supports Artifact Signing (<see cref="Library"/> and <see cref="Metadata"/>), a user-store certificate (<see cref="Thumbprint"/>),
/// or a certificate file for testing (<see cref="CertificateFile"/>).
/// </remarks>
public sealed record SigningSettings(string Tool, string? Library, string? Metadata, string? Thumbprint, string? CertificateFile, string? Timestamp) {
    public static SigningSettings Read(string path) {
        static void Good(bool ok, string path, string why) => Require.That(ok, "REL29", $"Signing settings `{path}` — {why}");
        Good(File.Exists(path), path, "file missing or inaccessible");
        var lines = File.ReadAllLines(path).Where(l => l.Length > 0 && l[0] != '#').ToArray();
        Good(lines.Length > 0 && lines[0] == "puck-signing 1", path, "first nonempty, non-comment line must be `puck-signing 1`");
        var given = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines.Skip(1)) {
            var space = line.IndexOf(' ', StringComparison.Ordinal);
            Good(space > 0 && line[..space] is "tool" or "library" or "metadata" or "thumbprint" or "certificate" or "timestamp", path, $"invalid line `{line}`. Expected `tool`, `library`, `metadata`, `thumbprint`, `certificate` or `timestamp` followed by a space and a value.");
            var value = Environment.ExpandEnvironmentVariables(line[(space + 1)..]);
            Good(!value.Contains('%', StringComparison.Ordinal), path, $"`%` remains after expanding `{line}`. Check the value and environment variables.");
            Good(given.TryAdd(line[..space], value), path, $"duplicate `{line[..space]}` entry");
        }
        string? Value(string key) => given.GetValueOrDefault(key);
        string? Existing(string key) {
            if (Value(key) is not { } named) {
                return null;
            }
            var full = Path.GetFullPath(named, Path.GetDirectoryName(Path.GetFullPath(path))!);
            Good(File.Exists(full), path, $"`{key}` file `{full}` missing or inaccessible");
            return full;
        }
        Good(given.ContainsKey("tool"), path, "missing `tool` entry for `signtool.exe`");
        Good(given.ContainsKey("library") == given.ContainsKey("metadata"), path, "`library` and `metadata` must appear together");
        Good(new[] { "library", "thumbprint", "certificate" }.Count(given.ContainsKey) == 1, path, "expected one signer (`library` with `metadata`, `thumbprint` or `certificate`)");
        Good(Value("thumbprint") is not { } t || t.Length == 40 && t.All(char.IsAsciiHexDigit), path, "`thumbprint` must contain 40 hex digits");
        // Artifact Signing certificates expire after three days; a timestamp permits verification after expiry.
        Good(given.ContainsKey("timestamp") || given.ContainsKey("certificate"), path, "missing `timestamp` server for the selected signer");
        return new(Existing("tool")!, Existing("library"), Existing("metadata"), Value("thumbprint"), Existing("certificate"), Value("timestamp"));
    }

    /// <summary>Returns SignTool command-line arguments for the configured signer and <paramref name="program"/>.</summary>
    public IEnumerable<string> Arguments(string program) => [
        "sign", "/v", "/fd", "SHA256",
        .. Timestamp is null ? Array.Empty<string>() : ["/tr", Timestamp, "/td", "SHA256"],
        .. Library is not null ? new[] { "/dlib", Library, "/dmdf", Metadata! } : Thumbprint is not null ? ["/sha1", Thumbprint] : ["/f", CertificateFile!],
        program,
    ];
}

/// <summary>Signs Windows executables with SignTool and verifies Authenticode trust via <c>WinVerifyTrust</c>.</summary>
public static class Authenticode {
    /// <summary>
    /// Signs <paramref name="program"/> in a temporary directory and verifies that only the Authenticode signature was added and that Windows trusts it.
    /// </summary>
    /// <remarks>Treats any non-zero SignTool exit code (including exit 2, such as a failed time stamp) as a failure (<c>REL28</c>).</remarks>
    public static byte[] Sign(string name, byte[] program, SigningSettings settings) {
        var dir = Directory.CreateTempSubdirectory("puck-sign-").FullName;
        try {
            var path = Path.Combine(dir, "puck.exe");
            File.WriteAllBytes(path, program);
            var start = new ProcessStartInfo(settings.Tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in settings.Arguments(path)) {
                start.ArgumentList.Add(a);
            }
            using var p = Process.Start(start) ?? throw new Win32Exception();
            var errors = p.StandardError.ReadToEndAsync();
            var said = p.StandardOutput.ReadToEnd();
            said += errors.GetAwaiter().GetResult();
            p.WaitForExit();
            Require.That(p.ExitCode == 0, "REL28", $"SignTool returned `{p.ExitCode}`{(p.ExitCode == 2 ? " (warning, such as a failed time stamp)" : "")} for `{name}`. Review the SignTool output:\n{said.Trim()}");
            var signed = File.ReadAllBytes(path);
            Require.That(PeSignature.Has(signed) && PeSignature.Remove(signed) is { } body && body.AsSpan().SequenceEqual(program), "REL28", $"SignTool exited with `0` for `{name}`, but the output file does not match the input program plus an Authenticode signature.");
            var status = Trust(path);
            Require.That(status == 0, "REL27", $"Windows does not trust the signature on `{name}` (`0x{status:x8}`: {Marshal.GetPInvokeErrorMessage(unchecked((int)status))}). Check the Windows trust status and certificate chain.");
            return signed;
        } finally {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>Writes <paramref name="program"/> to a temporary file and returns its <c>WinVerifyTrust</c> status code (0 means trusted).</summary>
    public static uint Trust(byte[] program) {
        var dir = Directory.CreateTempSubdirectory("puck-trust-").FullName;
        try {
            var path = Path.Combine(dir, "puck.exe");
            File.WriteAllBytes(path, program);
            return Trust(path);
        } finally {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// Calls <c>WinVerifyTrust</c> (<c>WINTRUST_ACTION_GENERIC_VERIFY_V2</c>) with no UI and full-chain revocation checking, returning <c>0</c> if trusted.
    /// </summary>
    public static uint Trust(string path) {
        if (!OperatingSystem.IsWindows()) {
            throw new PlatformNotSupportedException("Authenticode verification requires Windows");
        }
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        var name = Marshal.StringToHGlobalUni(path);
        var file = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
        try {
            Marshal.StructureToPtr(new FileInfo { Size = (uint)Marshal.SizeOf<FileInfo>(), Path = name }, file, false);
            var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), Ui = 2, Revocation = 1, Union = 1, File = file, StateAction = 1 };  // no UI, the whole chain, a file, verify
            var status = WinVerifyTrust(-1, in action, ref data);
            data.StateAction = 2;                                                                                                                  // close
            _ = WinVerifyTrust(-1, in action, ref data);
            return status;
        } finally {
            Marshal.FreeHGlobal(file);
            Marshal.FreeHGlobal(name);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInfo {  // WINTRUST_FILE_INFO
        public uint Size;
        public nint Path, Handle, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TrustData {  // WINTRUST_DATA
        public uint Size;
        public nint Policy, Sip;
        public uint Ui, Revocation, Union;
        public nint File;
        public uint StateAction;
        public nint State, Url;
        public uint Flags, UiContext;
        public nint Settings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    static extern uint WinVerifyTrust(nint window, in Guid action, ref TrustData data);
}
