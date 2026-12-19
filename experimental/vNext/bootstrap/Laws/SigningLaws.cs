using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Puck.Channel;
using Puck.Compiler;
using Puck.Crypto;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// Authenticode on a release's Windows programs (spec/release.md §5), by the same SignTool call a release makes, with a certificate
/// each law makes for itself. It is in no store, so Windows finds every one of these signatures whole and its root unknown.
/// </summary>
public static class SigningLaws {
    const uint UntrustedRoot = 0x800B0109, BadDigest = 0x80096010;

    /// <summary>A law's own judge: what Windows says, its unknown root the one thing forgiven.</summary>
    static uint Forgiving(string path) => Authenticode.Trust(path) is var said && said == UntrustedRoot ? 0 : said;

    static string SignTool() {
        var kits = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windows Kits", "10", "bin");
        return (Directory.Exists(kits) ? Directory.GetFiles(kits, "signtool.exe", SearchOption.AllDirectories) : [])
            .Where(f => f.Contains($"{Path.DirectorySeparatorChar}x64{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).LastOrDefault()
            ?? throw new LawFailure("not run: the Windows SDK's signtool.exe is not installed");
    }

    /// <summary>Settings for a signer of this law's own: a self-signed code-signing certificate in a file beside them.</summary>
    internal static string TestSigner(string dir) {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Windows programs are signed on Windows");
        }
        var tool = SignTool();
        using var key = RSA.Create(3072);
        var request = new CertificateRequest("CN=Puck laws' test signer", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllBytes(Path.Combine(dir, "test-signer.pfx"), certificate.Export(X509ContentType.Pfx));
        var settings = Path.Combine(dir, "signing.txt");
        File.WriteAllText(settings, $"puck-signing 1\n# a law's own signer\ntool {tool}\ncertificate test-signer.pfx\n");
        return settings;
    }

    internal static byte[] Signed(byte[] program, string settings) => Authenticode.Sign("a law's program", program, SigningSettings.Read(settings), Forgiving);

    /// <summary>The PE checksum of a file: its 16-bit words summed with the carries folded in, the field itself as 0, and the length.</summary>
    static uint CheckSum(byte[] file) {
        var sum = 0u;
        for (var i = 0; i < file.Length; i += 2) {
            sum += i is 0x98 or 0x9A ? 0u : (uint)(file[i] | (i + 1 < file.Length ? file[i + 1] << 8 : 0));
            sum = (sum & 0xFFFF) + (sum >> 16);
        }
        return sum + (uint)file.Length;
    }

    /// <summary>
    /// A real signature on a real stub: SignTool adds the certificate table, its entry and the CheckSum and changes nothing else, so
    /// what is left without them is the program that was signed, and it says what it is as before. Windows finds the signature whole
    /// and its root unknown; one changed byte makes it a bad digest. The tool takes it only from a judge that forgives the root.
    /// </summary>
    [Law("release/signature", Slow = true)]
    public static void Signature() {
        var dir = StubLaws.Fresh("release-signature");
        var settings = TestSigner(dir);
        var program = StubLaws.StubBytes(ExecutablePlatform.Windows, StubLaws.RootModule(Convert.FromHexString(ReleaseToolLaws.OwnerRoot)));
        Assert.Refuses("REL27", () => Authenticode.Sign("stub win", program, SigningSettings.Read(settings), Authenticode.Trust), "Windows does not know the test signer's root");
        var signed = Signed(program, settings);
        Assert.True(PeSignature.Has(signed) && !PeSignature.Has(program), "signed, and was not");
        Assert.Bytes(program, PeSignature.Remove(signed)!, "the program without its signature");
        Assert.Equal(PeIdentity.Read(program)!, PeIdentity.Read(signed)!, "a signed program says what it is");
        Assert.Equal(CheckSum(signed), BinaryPrimitives.ReadUInt32LittleEndian(signed.AsSpan(0x98)), "the CheckSum SignTool wrote is the file's");
        var other = PeIdentity.Read(program)! with { Version = "0.0.0.9", VersionText = new string('t', 128) };
        Assert.Bytes(PeIdentity.Stamp(program, other), PeIdentity.Stamp(signed, other), "a stamp of a signed program is the unsigned one's: the signature was of other bytes");
        Assert.Equal((UntrustedRoot, Authenticode.NoSignature), (Authenticode.Trust(signed, Authenticode.Trust), Authenticode.Trust(program, Authenticode.Trust)), "what Windows says: an unknown root, and no signature");
        var changed = signed.ToArray();
        changed[0x400] ^= 1;
        Assert.Equal(BadDigest, Authenticode.Trust(changed, Authenticode.Trust), "one byte of the code changed");

        var selector = Path.Combine(dir, "selector.exe");
        File.WriteAllBytes(selector, program);
        Assert.Refuses("REL27", () => Puck.Channel.Program.SignPrograms(SigningSettings.Read(settings), [selector], Authenticode.Trust), "puck-channel sign program asks Windows too");
        Assert.Bytes(program, File.ReadAllBytes(selector), "and leaves the program as it was");
        Assert.Equal(0, Puck.Channel.Program.SignPrograms(SigningSettings.Read(settings), [selector], Forgiving), "puck-channel sign program");
        Assert.Equal(0, Puck.Channel.Program.SignPrograms(SigningSettings.Read(settings), [selector], Forgiving), "and again, in place of the first signature");
        Assert.Bytes(program, PeSignature.Remove(File.ReadAllBytes(selector))!, "signed in place");
    }

    /// <summary>
    /// puck-channel release signs the Windows stub after its stamp and before the manifest, which names the signed bytes; an unchanged
    /// stub is the parent's signed file and is not signed again; a channel whose stub is signed takes no unsigned one; and a release
    /// that Windows would not trust is refused with nothing published.
    /// </summary>
    [Law("release/signed", Slow = true, Most = 112)]  // a release's products and both stubs
    public static void Release() {
        var dir = StubLaws.Fresh("release-signed");
        var settings = TestSigner(dir);
        var products = Path.Combine(dir, "products");
        var objects = Directory.CreateDirectory(Path.Combine(products, "o")).FullName;
        var image = StubLaws.ImageOf(StubLaws.Compile("module Hello\nexport fn run(host: Host, arena: ptr, boot: ptr) -> u32 { return 0 }\n"), "Hello");
        var node = StubLaws.NodePlan(new[] { new CodeEntry(Digest.Of(image), Seq<CodeSlot>.Empty) }, 0, PlanOs.Windows).Encode();
        foreach (var x in new[] { image, node, StubLaws.Empty.Encode() }) {
            File.WriteAllBytes(Path.Combine(objects, Digest.Of(x).ToString()), x);
        }
        var root = Convert.FromHexString(ReleaseToolLaws.OwnerRoot);
        var session = new Session();  // the two stubs differ in their root module alone
        string Stub(string name, byte[] key) {
            var path = Path.Combine(dir, name);
            File.WriteAllBytes(path, StubLaws.StubBytes(ExecutablePlatform.Windows, StubLaws.RootModule(key), session: session));
            return path;
        }
        var (first, changed) = (Stub("first.exe", root), Stub("changed.exe", [.. root, 2]));
        var (secret, cert) = (Path.Combine(dir, "signer.secret"), Path.Combine(dir, "signer.cert"));
        File.WriteAllBytes(secret, Releases.SignerSecret);
        File.WriteAllText(cert, ReleaseToolLaws.OwnerCert.Text);
        var store = new Puck.Channel.Store(Path.Combine(dir, "server"));
        var server = new ChannelServer(store, ReleaseToolLaws.OwnerRoot, () => 1_800_000_000);
        try {
            var at = $"127.0.0.1:{server.Start(new IPEndPoint(IPAddress.Loopback, 0)).Port}";
            int Publish(string stub, string how, Func<string, uint> trust) => Puck.Channel.Program.ReleaseAsync(at, "test", secret, cert, products,
                [$"stub:win={stub}", $"node:win={Digest.Of(node)}", .. how.Length == 0 ? Array.Empty<string>() : [how]], trust).GetAwaiter().GetResult();
            Manifest Head() => Manifest.Parse(Encoding.ASCII.GetString(store.Read(Digest.Parse(Encoding.ASCII.GetString(store.ReadRecord("heads/test")!).Trim(), "REL03", "head"))!));
            byte[] Win(Manifest m) => store.Read(m.Stubs.Single().Hash)!;

            Assert.Equal(2, Publish(first, "", Forgiving), "a Windows stub with neither signing nor unsigned is not released by omission");
            Assert.Refuses("REL27", () => Publish(first, $"signing={settings}", Authenticode.Trust), "a signature Windows does not trust");
            Assert.True(store.ReadRecord("heads/test") is null, "and nothing was published");

            Assert.Equal(0, Publish(first, "unsigned", Forgiving), "an unsigned release");
            var unsigned = Win(Head());
            Assert.Equal(0, Publish(first, $"signing={settings}", Forgiving), "the same stub, signed");
            var second = Head();
            Assert.True(!PeSignature.Has(unsigned) && PeSignature.Has(Win(second)), "an unsigned stub is not kept by a release that signs");
            Assert.Equal("0.0.0.2", PeIdentity.Read(Win(second))!.Version, "so it is this release's");
            Assert.Equal(UntrustedRoot, Authenticode.Trust(Win(second), Authenticode.Trust), "the published bytes are the signed ones");
            foreach (var how in new[] { $"signing={settings}", "unsigned" }) {
                Assert.Equal(0, Publish(first, how, Forgiving), $"an unchanged stub, {how}");
                Assert.Equal(second.Stubs.Single().Hash, Head().Stubs.Single().Hash, "is the parent's signed file, version and signature");
            }
            var before = Head().Name;
            Assert.Refuses("REL30", () => Publish(changed, "unsigned", Forgiving), "an unsigned stub after a signed one");
            Assert.Equal(before, Head().Name, "and the head stays");
            Assert.Equal(0, Publish(changed, $"signing={settings}", Forgiving), "a changed stub, signed");
            Assert.Equal((5ul, "0.0.0.5", true), (Head().Sequence, PeIdentity.Read(Win(Head()))!.Version, PeSignature.Has(Win(Head()))), "is new, signed, and this release's");
        } finally {
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>The settings of a signer: each refusal, and SignTool's arguments for Artifact Signing as Microsoft documents them.</summary>
    [Law("release/signing-settings")]
    public static void Settings() {
        var dir = StubLaws.Fresh("signing-settings");
        foreach (var f in new[] { "signtool.exe", "lib.dll", "meta.json", "a.pfx" }) {
            File.WriteAllText(Path.Combine(dir, f), "");
        }
        var file = Path.Combine(dir, "signing.txt");
        SigningSettings Read(string lines) {
            File.WriteAllText(file, "puck-signing 1\n" + lines);
            return SigningSettings.Read(file);
        }
        const string time = "timestamp http://timestamp.acs.microsoft.com\n";
        string At(string name) => Path.Combine(dir, name);
        Assert.Equal($"sign|/v|/fd|SHA256|/tr|http://timestamp.acs.microsoft.com|/td|SHA256|/dlib|{At("lib.dll")}|/dmdf|{At("meta.json")}|x.exe",
            string.Join('|', Read($"tool signtool.exe\nlibrary lib.dll\nmetadata meta.json\n{time}").Arguments("x.exe")), "Artifact Signing");
        Assert.Equal($"sign|/v|/fd|SHA256|/tr|http://timestamp.acs.microsoft.com|/td|SHA256|/sha1|{new string('a', 40)}|x.exe",
            string.Join('|', Read($"tool signtool.exe\nthumbprint {new string('a', 40)}\n{time}").Arguments("x.exe")), "a certificate in the user's store");
        Assert.Equal($"sign|/v|/fd|SHA256|/f|{At("a.pfx")}|x.exe", string.Join('|', Read("tool signtool.exe\ncertificate a.pfx\n").Arguments("x.exe")), "a certificate file");
        foreach (var (lines, what) in new[] {
            ("", "no tool"), ($"tool signtool.exe\n{time}", "no signer"), ($"tool signtool.exe\nlibrary lib.dll\n{time}", "a library with no metadata"),
            ($"tool signtool.exe\nthumbprint {new string('a', 40)}\ncertificate a.pfx\n{time}", "two signers"), ("tool signtool.exe\nlibrary lib.dll\nmetadata meta.json\n", "no time stamp"),
            ($"tool signtool.exe\nthumbprint {new string('a', 40)}\n", "no time stamp for a store's certificate"), ($"tool signtool.exe\nthumbprint abc\n{time}", "a short thumbprint"),
            ("tool absent.exe\ncertificate a.pfx\n", "a tool that is not there"), ("tool %PUCK_NO_SUCH%\\signtool.exe\ncertificate a.pfx\n", "a variable that is not set"),
            ("tool signtool.exe\ntool signtool.exe\ncertificate a.pfx\n", "a line twice"), ("tool signtool.exe\npassword x\n", "an unknown line"),
        }) {
            Assert.Refuses("REL29", () => Read(lines), what);
        }
        Assert.Refuses("REL29", () => SigningSettings.Read(At("none.txt")), "no settings");
    }
}
