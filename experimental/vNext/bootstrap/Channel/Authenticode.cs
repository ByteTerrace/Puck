using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Channel;

/// <summary>
/// How a release's Windows programs are signed (spec/release.md §5), read from a settings file: SignTool, and what it signs with:
/// Artifact Signing's library and account, a certificate in this user's store by its thumbprint, or a certificate file, which is for tests.
/// </summary>
public sealed record SigningSettings(string Tool, string? Library, string? Metadata, string? Thumbprint, string? CertificateFile, string? Timestamp) {
    public static SigningSettings Read(string path) {
        static void Good(bool ok, string path, string why) => Require.That(ok, "REL29", $"the signing settings {path}: {why}");
        Good(File.Exists(path), path, "there is no such file");
        var lines = File.ReadAllLines(path).Where(l => l.Length > 0 && l[0] != '#').ToArray();
        Good(lines.Length > 0 && lines[0] == "puck-signing 1", path, "the first line must be 'puck-signing 1'");
        var given = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines.Skip(1)) {
            var space = line.IndexOf(' ', StringComparison.Ordinal);
            Good(space > 0 && line[..space] is "tool" or "library" or "metadata" or "thumbprint" or "certificate" or "timestamp", path, $"'{line}' is not tool, library, metadata, thumbprint, certificate or timestamp and its value");
            var value = Environment.ExpandEnvironmentVariables(line[(space + 1)..]);
            Good(!value.Contains('%', StringComparison.Ordinal), path, $"'{line}' names an environment variable that is not set");
            Good(given.TryAdd(line[..space], value), path, $"two {line[..space]} lines");
        }
        string? Value(string key) => given.GetValueOrDefault(key);
        string? Existing(string key) {
            if (Value(key) is not { } named) {
                return null;
            }
            var full = Path.GetFullPath(named, Path.GetDirectoryName(Path.GetFullPath(path))!);
            Good(File.Exists(full), path, $"its {key}, {full}, is not there");
            return full;
        }
        Good(given.ContainsKey("tool"), path, "it names no tool, the path of signtool.exe");
        Good(given.ContainsKey("library") == given.ContainsKey("metadata"), path, "library and metadata go together");
        Good(new[] { "library", "thumbprint", "certificate" }.Count(given.ContainsKey) == 1, path, "it must name one signer: library and metadata, or thumbprint, or certificate");
        Good(Value("thumbprint") is not { } t || t.Length == 40 && t.All(char.IsAsciiHexDigit), path, "a thumbprint is 40 hex digits");
        // Artifact Signing's certificates last three days: without a time stamp the signature would end with them.
        Good(given.ContainsKey("timestamp") || given.ContainsKey("certificate"), path, "it names no timestamp server; without one the signature ends with its certificate");
        return new(Existing("tool")!, Existing("library"), Existing("metadata"), Value("thumbprint"), Existing("certificate"), Value("timestamp"));
    }

    /// <summary>SignTool's arguments, as Microsoft documents them for each signer.</summary>
    public IEnumerable<string> Arguments(string program) => [
        "sign", "/v", "/fd", "SHA256",
        .. Timestamp is null ? Array.Empty<string>() : ["/tr", Timestamp, "/td", "SHA256"],
        .. Library is not null ? new[] { "/dlib", Library, "/dmdf", Metadata! } : Thumbprint is not null ? ["/sha1", Thumbprint] : ["/f", CertificateFile!],
        program,
    ];
}

/// <summary>Signs programs with SignTool, and asks Windows what it thinks of a signature.</summary>
public static class Authenticode {
    /// <summary>TRUST_E_NOSIGNATURE: no signature.</summary>
    public const uint NoSignature = 0x800B0100;

    /// <summary>
    /// The program signed, its signature asked about (<paramref name="trust"/>, 0 for trusted) before anyone is given it. SignTool ends with 2 when
    /// the time stamp failed, which is a failure here; and the signed file must be the given one and a signature, nothing else.
    /// </summary>
    public static byte[] Sign(string name, byte[] program, SigningSettings settings, Func<string, uint> trust) {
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
            Require.That(p.ExitCode == 0, "REL28", $"{name} was not signed: signtool ended with {p.ExitCode}{(p.ExitCode == 2 ? ", a warning, which a failed time stamp is" : "")}; it said: {said.Trim()}");
            var signed = File.ReadAllBytes(path);
            Require.That(PeSignature.Has(signed) && PeSignature.Remove(signed) is { } body && body.AsSpan().SequenceEqual(program), "REL28", $"{name} was not signed: signtool ended with 0, but its file is not the given program and a signature");
            var status = trust(path);
            Require.That(status == 0, "REL27", $"{name}'s signature is not trusted by this Windows (0x{status:x8}: {Marshal.GetPInvokeErrorMessage(unchecked((int)status))}); sign it with a certificate players' Windows trusts");
            return signed;
        } finally {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>What Windows says of bytes' signature, written where it can read them.</summary>
    public static uint Trust(byte[] program, Func<string, uint> trust) {
        var dir = Directory.CreateTempSubdirectory("puck-trust-").FullName;
        try {
            var path = Path.Combine(dir, "puck.exe");
            File.WriteAllBytes(path, program);
            return trust(path);
        } finally {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// WinVerifyTrust's answer for a file under WINTRUST_ACTION_GENERIC_VERIFY_V2, with no window: 0 for a signature that is whole and
    /// chains to a root this Windows trusts, the whole chain's revocation asked about.
    /// </summary>
    public static uint Trust(string path) {
        if (!OperatingSystem.IsWindows()) {
            throw new PlatformNotSupportedException("only Windows can sign a Windows program or check its signature; release from Windows");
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
