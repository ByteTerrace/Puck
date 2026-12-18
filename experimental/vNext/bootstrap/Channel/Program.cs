using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Channel;

/// <summary>puck-channel: the channel server and the publisher, for developer machines (spec/channel.md).</summary>
public static class Program {
    const string Usage = """
        puck-channel serve <store directory> <root public key, 64 hex> [<address:port>, default 127.0.0.1:7311]
            serves the store's channels until Ctrl+C; heads are accepted only if they verify under the root
        puck-channel key <secret file>
            makes a signing secret in the file if it has none, and prints its public key
        puck-channel certify <root secret file> <signer public key, 64 hex> <channel>[,<channel>...] <not-after, Unix seconds>
            prints a signer certificate (spec/release.md §2) signed by the root
        puck-channel publish <host:port> <channel> <secret file> <certificate file> <product>...
            publishes the next release: each product is stub:<platform>=<file>, node:<platform>=<file>,
            world:<family>=<file> or object=<file>; prints the new head's sequence and name
        """;

    public static async Task<int> Main(string[] args) {
        try {
            return args switch {
                ["serve", var dir, var rootKey] => await Serve(dir, rootKey, "127.0.0.1:7311"),
                ["serve", var dir, var rootKey, var at] => await Serve(dir, rootKey, at),
                ["key", var file] => Key(file),
                ["certify", var rootSecret, var key, var channels, var notAfter] => Certify(rootSecret, key, channels, notAfter),
                ["publish", var server, var channel, var secret, var certificate, .. var products] when products.Length > 0 =>
                    await Publish(server, channel, secret, certificate, products),
                _ => Fail(Usage, 2),
            };
        } catch (Refusal r) {
            return Fail(r.Message, 1);
        } catch (Exception e) when (e is IOException or SocketException or InvalidOperationException or ArgumentException or FormatException or UnauthorizedAccessException) {
            return Fail(e.Message, 1);
        }
    }

    static async Task<int> Serve(string dir, string rootKey, string at) {
        var root = Digest.Parse(rootKey, "REL03", "root public key");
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
            File.WriteAllBytes(file, RandomNumberGenerator.GetBytes(Ed25519.SecretSize));
        }
        Console.WriteLine(Signatures.PublicKey(Secret(file)));
        return 0;
    }

    static int Certify(string rootSecret, string key, string channels, string notAfter) {
        var secret = Secret(rootSecret);
        var unsigned = new Certificate(Digest.Parse(key, "REL03", "signer public key"), channels.Split(','), Lines(notAfter), Signatures.PublicKey(secret), new string('0', 128));
        Console.Write(Certificate.Parse(Signatures.Sign(unsigned, secret).Text).Text);
        return 0;
    }

    static async Task<int> Publish(string server, string channel, string secretFile, string certificateFile, string[] products) {
        var (host, port) = HostPort(server);
        var certificate = Certificate.Parse(File.ReadAllText(certificateFile, Encoding.ASCII));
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

    static byte[] Secret(string file) {
        var secret = File.ReadAllBytes(file);
        return secret.Length == Ed25519.SecretSize ? secret : throw new ArgumentException($"{file} holds {secret.Length} bytes, not a {Ed25519.SecretSize}-byte secret");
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
