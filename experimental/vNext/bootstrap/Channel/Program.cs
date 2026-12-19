using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Puck.Crypto;
using Puck.Executables;
using Puck.Formats;

namespace Puck.Channel;

/// <summary>puck-channel: the channel server and the publisher, for developer machines (spec/channel.md).</summary>
public static class Program {
    const string Usage = """
        puck-channel serve <store directory> <root public key, 194 hex> [<address:port>, default 127.0.0.1:7311]
            serves the store's channels until Ctrl+C; heads are accepted only if they verify under the root
        puck-channel root <secret file>
            makes the owner's root secret (ECDSA P-384) in the file if it has none, and prints its public key
        puck-channel key <secret file>
            makes this machine's signing secret (ECDSA P-384) in the file if it has none, and prints its public key
        puck-channel certify <root secret file> <signer public key file> <channel>[,<channel>...] <not-after, Unix seconds>
            prints a signer certificate (spec/release.md §2) for the key printed by 'key', signed by the root
        puck-channel sign build <secret file> <body file> <certificate file>
        puck-channel sign lease|prepare|report <secret file> <body file>
            reads the exact signing input and writes the complete record to stdout (lease and prepare are binary)
        puck-channel sign program <signing settings> <program>...
            signs Windows programs of a release in place (the selector, which no release carries), and checks that Windows trusts them
        puck-channel publish <host:port> <channel> <secret file> <certificate file> <product>...
            publishes the next release: each product is stub:<platform>=<file>, node:<platform>=<file>,
            world:<family>=<file> or object=<file>; prints the new head's sequence and name
        puck-channel release <host:port> <channel> <secret file> <certificate file> <products directory> <role>...
            publishes puckc's products as the next release: each role is stub:<platform>=<file>, node:<platform>=<plan>
            or world:<family>=<plan>, a plan by its file or its hash in the directory (o/<hash>, as puckc writes it);
            the closure is every product the plans name, read from the directory; a stub that carries the public
            test root is refused (REL22), and so is a Windows one with no product and version (REL24). The
            tool gives the Windows stub the release's version, or keeps the last release's stub where only
            that differs. With a Windows stub one more argument is needed: signing=<signing settings>, to sign it,
            or unsigned, for a channel no player uses
        """;

    public static async Task<int> Main(string[] args) {
        try {
            return args switch {
                ["serve", var dir, var rootKey] => await Serve(dir, rootKey, "127.0.0.1:7311"),
                ["serve", var dir, var rootKey, var at] => await Serve(dir, rootKey, at),
                ["root", var file] => Key(file),
                ["key", var file] => Key(file),
                ["certify", var rootSecret, var key, var channels, var notAfter] => Certify(rootSecret, key, channels, notAfter),
                ["sign", "build", var secret, var body, var cert] => SignBuild(Secret(secret), body, cert),
                ["sign", "lease" or "prepare" or "report", var secret, var body] => SignInput(args[1], Secret(secret), File.ReadAllBytes(body)),
                ["sign", "program", var settings, .. var programs] when programs.Length > 0 => SignPrograms(SigningSettings.Read(settings), programs, Authenticode.Trust),
                ["publish", var server, var channel, var secret, var certificate, .. var products] when products.Length > 0 =>
                    await Publish(server, channel, secret, certificate, products),
                ["release", var server, var channel, var secret, var certificate, var directory, .. var roles] when roles.Length > 0 =>
                    await ReleaseAsync(server, channel, secret, certificate, directory, roles, Authenticode.Trust),
                _ => Fail(Usage, 2),
            };
        } catch (Refusal r) {
            return Fail(r.Message, 1);
        } catch (Exception e) when (e is IOException or SocketException or InvalidOperationException or ArgumentException or FormatException
            or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or PlatformNotSupportedException
            or System.ComponentModel.Win32Exception) {
            return Fail(e.Message, 1);
        }
    }

    static async Task<int> Serve(string dir, string rootKey, string at) {
        var root = rootKey.Length == 2 * P384Signature.PublicKeySize && Hex.IsLower(rootKey) ? rootKey : throw new ArgumentException($"the root public key is {2 * P384Signature.PublicKeySize} lowercase hex digits ({P384Signature.Scheme}), as puck-channel root prints it");
        P384Signature.CheckPoint(Convert.FromHexString(root));
        var server = new ChannelServer(new Store(dir), root, () => (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var bound = server.Start(IPEndPoint.Parse(at));
        Console.WriteLine($"puck-channel serving {Path.GetFullPath(dir)} on {bound}, root {root}");
        var stop = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => {
            e.Cancel = true;
            stop.TrySetResult();
        };
        await stop.Task;
        await server.DisposeAsync();
        return 0;
    }

    static int Key(string file) {
        if (!File.Exists(file)) {
            File.WriteAllBytes(file, EcdsaP384.NewSecretKey());
        }
        Console.WriteLine(Signatures.PublicKey(Secret(file)));
        return 0;
    }

    static int Certify(string rootSecret, string keyFile, string channels, string notAfter) {
        var secret = Secret(rootSecret);
        var key = File.ReadAllText(keyFile, Encoding.Latin1).Trim();
        var unsigned = new Certificate(key, channels.Split(','), Lines(notAfter), Signatures.PublicKey(secret), P384Signature.PlaceholderHex);
        Console.Write(Certificate.Parse(Signatures.Sign(Certificate.Parse(unsigned.Text), secret).Text).Text);
        return 0;
    }

    static int SignBuild(byte[] secret, string body, string cert) {
        var build = BuildAssociation.ParseBody(Encoding.Latin1.GetString(File.ReadAllBytes(body)));
        Console.Write(Signatures.Sign(build, ReadCertificate(cert), secret).Text);
        return 0;
    }

    static int SignInput(string kind, byte[] secret, byte[] body) {
        var signer = Signatures.NodeId(EcdsaP384.PublicKey(secret));
        if (kind == "lease") {
            var lease = Lease.DecodeBody(body);
            Console.OpenStandardOutput().Write(lease.Signed(signer, Signatures.SignRecord(body, secret)));
        } else if (kind == "prepare") {
            var prepare = Prepare.DecodeBody(body);
            if (prepare.Node != signer) {
                return Fail("the prepare names another node", 1);
            }
            Console.OpenStandardOutput().Write(prepare.Signed(Signatures.SignRecord(body, secret)));
        } else {
            var report = Report.ParseBody(Encoding.Latin1.GetString(body));
            if (report.Node != signer) {
                return Fail("the report names another node", 1);
            }
            Console.Write(Signatures.Sign(report, secret));
        }
        return 0;
    }

    /// <summary>Signs each program in place, once it is known to say what it is and to carry no test root; one that cannot be signed is left as it was.</summary>
    public static int SignPrograms(SigningSettings settings, string[] programs, Func<string, uint> trust) {
        foreach (var path in programs) {
            var bytes = File.ReadAllBytes(path);
            CheckStub("win", bytes);
            var temporary = path + ".signing";
            File.WriteAllBytes(temporary, Authenticode.Sign(Path.GetFileName(path), PeSignature.Remove(bytes)!, settings, trust));
            File.Move(temporary, path, overwrite: true);
            Console.WriteLine($"signed {path} {Digest.Of(File.ReadAllBytes(path))}");
        }
        return 0;
    }

    static Certificate ReadCertificate(string path) => Certificate.Parse(Encoding.Latin1.GetString(File.ReadAllBytes(path)));

    static async Task<int> Publish(string server, string channel, string secretFile, string certificateFile, string[] products) {
        var (host, port) = HostPort(server);
        var certificate = ReadCertificate(certificateFile);
        List<(string, byte[])> stubs = [], nodes = [], worlds = [];
        List<byte[]> objects = [];
        foreach (var p in products) {
            var eq = p.IndexOf('=', StringComparison.Ordinal);
            if (eq < 0) {
                return Fail($"'{p}' is not <role>=<file>\n{Usage}", 2);
            }
            var (role, bytes) = (p[..eq], File.ReadAllBytes(p[(eq + 1)..]));
            var colon = role.IndexOf(':', StringComparison.Ordinal);
            var (kind, name) = colon < 0 ? (role, "") : (role[..colon], role[(colon + 1)..]);
            switch (kind) {
                case "stub": stubs.Add((name, bytes)); break;
                case "node": nodes.Add((name, bytes)); break;
                case "world": worlds.Add((name, bytes)); break;
                case "object" when name.Length == 0: objects.Add(bytes); break;
                default: return Fail($"'{role}' is not stub:<platform>, node:<platform>, world:<family> or object\n{Usage}", 2);
            }
        }
        await using var client = new ChannelClient(host, port);
        var m = await new Publisher(client, channel, certificate, Secret(secretFile)).PublishAsync(new Release(stubs, nodes, worlds, objects));
        Console.WriteLine($"channel {channel} head {m.Sequence} {m.Name}");
        return 0;
    }

    /// <summary>The public test root (spec/release.md, Vectors): its secret is SHA-384(tag("puck.test.root.ecdsa")).</summary>
    public static byte[] TestRoot { get; } = EcdsaP384.PublicKey(System.Security.Cryptography.SHA384.HashData(Hash.Tag("puck.test.root.ecdsa")));

    /// <summary>Refuses a stub that carries the public test root (REL22): a stub trusts the root compiled into it.</summary>
    public static void CheckStub(string platform, byte[] stub) {
        Require.That(stub.AsSpan().IndexOf(TestRoot) < 0, "REL22", $"stub {platform} carries the public test root, which trusts anyone who reads spec/release.md; link it with the owner's root, src/stub/root.puck");
        Require.That(platform != "win" || PeIdentity.Read(stub) is not null, "REL24", $"stub {platform} does not say what it is: it has no manifest and version as puckc writes them; link it with --product, --company and --version");
    }

    /// <summary>
    /// The identity a release gives its Windows stub (spec/release.md §5): the version is the sequence's high and low 16 bits
    /// under 0.0, and its text the sequence and its parent, since a manifest names its stubs and so no stub can name its manifest.
    /// </summary>
    public static ProgramIdentity Stamped(ProgramIdentity identity, ulong sequence, Digest parent) {
        Require.That(sequence <= uint.MaxValue, "REL25", $"sequence {sequence} is past 4294967295, the last a Windows version holds; start a new channel");
        return identity with { Version = string.Create(CultureInfo.InvariantCulture, $"0.0.{sequence >> 16}.{sequence & 0xFFFF}"), VersionText = string.Create(CultureInfo.InvariantCulture, $"sequence {sequence}, parent {parent.ToString()[..16]}") };
    }

    /// <summary>
    /// The Windows stub of the release after <paramref name="parent"/>: the parent's own where only its version and signature
    /// differ, for a stub that changes restarts every player (spec/release.md §5), else this one with the release's version,
    /// signed. A parent's stub that is unsigned, or whose signature Windows no longer trusts, is not kept by a release that signs.
    /// </summary>
    static async Task<byte[]> StubFor(ChannelClient client, Manifest? parent, byte[] stub, SigningSettings? signing, Func<string, uint> trust) {
        var mine = PeIdentity.Read(stub)!;
        if (parent?.Stubs.FirstOrDefault(s => s.Platform == "win") is { } last) {
            var held = await client.SendAsync("GET", $"/o/{last.Hash}");
            Require.That(held.Status == 200 && Digest.Of(held.Body) == last.Hash, "REL26", $"the channel does not give the last release's stub win {last.Hash} (it answered {held.Head.StartLine}), so whether this one changed is unknown; restore it, then release again");
            var signed = PeSignature.Has(held.Body);
            if (PeIdentity.Read(held.Body) is { } kept && PeIdentity.Stamp(stub, mine with { Version = kept.Version, VersionText = kept.VersionText }).AsSpan().SequenceEqual(PeSignature.Remove(held.Body))
                && (signing is null || signed && Authenticode.Trust(held.Body, trust) == 0)) {
                return held.Body;
            }
            Require.That(signing is not null || !signed, "REL30", "stub win is not signed and the last release's is, so every player's stub would refuse it; give signing=<signing settings>");
        }
        var stamped = PeIdentity.Stamp(stub, Stamped(mine, (parent?.Sequence ?? 0) + 1, parent?.Name ?? Digest.Zero));
        return signing is null ? stamped : Authenticode.Sign("stub win", stamped, signing, trust);
    }

    /// <summary>The verb release; <paramref name="trust"/> is what Windows says of a signed file (<see cref="Authenticode.Trust(string)"/>), 0 for trusted.</summary>
    public static async Task<int> ReleaseAsync(string server, string channel, string secretFile, string certificateFile, string directory, string[] roles, Func<string, uint> trust) {
        var (host, port) = HostPort(server);
        var certificate = ReadCertificate(certificateFile);
        byte[] Product(Digest d) => File.ReadAllBytes(Path.Combine(directory, "o", d.ToString()));
        byte[] Named(string text) => File.Exists(text) ? File.ReadAllBytes(text) : Product(Digest.Parse(text, "REL03", "a plan named by hash"));
        List<(string, byte[])> stubs = [], nodes = [], worlds = [];
        SigningSettings? signing = null;
        var unsigned = false;
        foreach (var r in roles) {
            if (r == "unsigned") {
                unsigned = true;
                continue;
            }
            if (r.StartsWith("signing=", StringComparison.Ordinal)) {
                signing = SigningSettings.Read(r["signing=".Length..]);
                continue;
            }
            var eq = r.IndexOf('=', StringComparison.Ordinal);
            var colon = r.IndexOf(':', StringComparison.Ordinal);
            if (eq < 0 || colon < 0 || colon > eq) {
                return Fail($"'{r}' is not <role>:<name>=<file or hash>\n{Usage}", 2);
            }
            var (kind, name, value) = (r[..colon], r[(colon + 1)..eq], r[(eq + 1)..]);
            switch (kind) {
                case "stub":
                    var stub = File.ReadAllBytes(value);
                    CheckStub(name, stub);
                    stubs.Add((name, stub));
                    break;
                case "node": nodes.Add((name, Named(value))); break;
                case "world": worlds.Add((name, Named(value))); break;
                default: return Fail($"'{kind}' is not stub, node or world\n{Usage}", 2);
            }
        }
        if (stubs.Any(s => s.Item1 == "win") && unsigned == signing is not null) {
            return Fail("a release with a Windows stub says one of signing=<signing settings>, to sign it, and unsigned, for a channel no player uses", 2);
        }
        var plans = nodes.Concat(worlds).Select(p => Plan.Decode(p.Item2));
        var objects = Closure.Of(plans, Product).Select(Product).ToList();
        await using var client = new ChannelClient(host, port);
        var m = await new Publisher(client, channel, certificate, Secret(secretFile)).PublishAsync(async parent => {
            List<(string, byte[])> stamped = [];
            foreach (var (name, stub) in stubs) {
                stamped.Add((name, name == "win" ? await StubFor(client, parent, stub, signing, trust) : stub));
            }
            return new Release(stamped, nodes, worlds, objects);
        });
        Console.WriteLine($"channel {channel} head {m.Sequence} {m.Name}");
        return 0;
    }

    static byte[] Secret(string file) {
        const int size = P384Signature.ScalarSize;
        var secret = File.ReadAllBytes(file);
        return secret.Length == size ? secret : throw new ArgumentException($"{file} holds {secret.Length} bytes, not a {size}-byte secret");
    }

    static ulong Lines(string number) => ulong.Parse(number, NumberStyles.None, CultureInfo.InvariantCulture);

    static (string Host, int Port) HostPort(string at) {
        var colon = at.LastIndexOf(':');
        return colon > 0 && int.TryParse(at[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            ? (at[..colon], port)
            : throw new ArgumentException($"'{at}' is not <host>:<port>");
    }

    static int Fail(string text, int code) {
        Console.Error.WriteLine(text);
        return code;
    }
}
