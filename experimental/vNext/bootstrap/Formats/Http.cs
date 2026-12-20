using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Formats;

/// <summary>An HTTP/1.1 message of the channel's subset (spec/channel.md §1, RFC 9112).</summary>
public sealed partial record HttpMessage(string StartLine, Seq<(string Name, string Value)> Headers, byte[] Body) {
    public const int MaxHeaderBlock = 8192;

    const string LengthError = "the message has a body but no Content-Length, or Transfer-Encoding: the channel takes neither chunked bodies nor bodies without a length";

    public long? ContentLength {
        get {
            if (Header("Content-Length") is not { } text) {
                return null;
            }
            Require.That(long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var length), "CHN04", LengthError);
            return length;
        }
    }

    public bool IsRequest => !StartLine.StartsWith("HTTP/", StringComparison.Ordinal);
    public string Method => StartLine.Split(' ')[0];
    public string Target => StartLine.Split(' ')[1];
    public int Status => int.Parse(StartLine.Split(' ')[1], CultureInfo.InvariantCulture);

    public string? Header(string name) => Headers.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    public static HttpMessage Request(string method, string target, IEnumerable<(string, string)> headers, byte[]? body = null) =>
        With($"{method} {target} HTTP/1.1", headers, body ?? [], method is "PUT" or "POST");

    public static HttpMessage Response(int status, string reason, IEnumerable<(string, string)> headers, byte[]? body = null) =>
        With($"HTTP/1.1 {status} {reason}", headers, body ?? [], true);

    static HttpMessage With(string start, IEnumerable<(string, string)> headers, byte[] body, bool length) {
        var list = headers.ToList();
        if (length && !list.Any(h => h.Item1 == "Content-Length")) {
            list.Add(("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture)));
        }
        return new HttpMessage(start, list.ToArray(), body);
    }

    public byte[] Encode() {
        var sb = new StringBuilder();
        sb.Append(StartLine).Append("\r\n");
        foreach (var (n, v) in Headers) {
            sb.Append(n).Append(": ").Append(v).Append("\r\n");
        }
        sb.Append("\r\n");
        return [.. Encoding.ASCII.GetBytes(sb.ToString()), .. Body];
    }

    /// <summary>Reads one message. A HEAD response's Content-Length describes a body that is not sent: say so with <paramref name="headResponse"/>.</summary>
    public static HttpMessage Decode(ReadOnlySpan<byte> bytes, bool headResponse = false) {
        var msg = DecodeHead(bytes, out var consumed);
        var rest = bytes[consumed..];
        Require.That(rest.IsEmpty || msg.ContentLength.HasValue, "CHN04", LengthError);
        var length = headResponse && !msg.IsRequest ? 0 : msg.ContentLength ?? 0;
        Require.That(rest.Length >= length, "CHN01", "the message ends inside its body; read until the blank line and then Content-Length bytes");
        Require.That(rest.Length == length, "CHN01", $"the message has {rest.Length - length} bytes after its body; one message per vector, so read Content-Length bytes and stop");
        return msg with { Body = rest.ToArray() };
    }

    /// <summary>Reads through the first blank line. The caller owns the body and all following messages.</summary>
    public static HttpMessage DecodeHead(ReadOnlySpan<byte> bytes, out int consumed) {
        var end = bytes.IndexOf("\r\n\r\n"u8);
        if (end < 0) {
            Require.That(bytes.Length <= MaxHeaderBlock, "CHN07", "the header block is over 8 KiB; send fewer or shorter headers");
            throw new Refusal("CHN01", "the message ends inside its header block; read until the blank line and then Content-Length bytes");
        }
        Require.That(end + 4 <= MaxHeaderBlock, "CHN07", "the header block is over 8 KiB; send fewer or shorter headers");
        var head = Encoding.ASCII.GetString(bytes[..end]);
        var lines = head.Split("\r\n");
        var start = lines[0];
        var request = RequestLine().IsMatch(start);
        var response = StatusLine().IsMatch(start);
        Require.That(request || response, "CHN02", $"'{start}' is not an HTTP/1.1 {(start.StartsWith("HTTP", StringComparison.Ordinal) ? "status" : "request")} line; write '{(start.StartsWith("HTTP", StringComparison.Ordinal) ? "HTTP/1.1 200 OK" : "GET /c/test/head HTTP/1.1")}'");
        var headers = new List<(string, string)>();
        foreach (var line in lines.Skip(1)) {
            var colon = line.IndexOf(':');
            Require.That(colon > 0 && line[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && (line.Length == colon + 1 || line[colon + 1] == ' '), "CHN03", $"header line '{line}' is not 'Name: value'; write one header per line");
            headers.Add((line[..colon], line[(colon + 1)..].Trim()));
        }
        var msg = new HttpMessage(start, headers.ToArray(), []);
        Require.That(msg.Header("Transfer-Encoding") is null, "CHN04", LengthError);
        Require.That(msg.ContentLength.HasValue || !(request && msg.Method is "PUT" or "POST"), "CHN04", LengthError);
        consumed = end + 4;
        return msg;
    }

    [GeneratedRegex("^(GET|HEAD|PUT|POST|DELETE|OPTIONS|PATCH) [^ ]+ HTTP/1\\.1$")]
    private static partial Regex RequestLine();

    [GeneratedRegex("^HTTP/1\\.1 [1-5][0-9][0-9] [ -~]*$")]
    private static partial Regex StatusLine();
}

/// <summary>The channel's routes (spec/channel.md §2-§6): which endpoint a request is, or CHN05/CHN06.</summary>
public static partial class ChannelRoute {
    public sealed record Route(string Endpoint, string Key);

    [GeneratedRegex("^/c/([a-z0-9-]{1,32})/head$")] private static partial Regex Head();
    [GeneratedRegex("^/o/([0-9a-f]{64})$")] private static partial Regex Object();
    [GeneratedRegex("^/d/([0-9a-f]{64})$")] private static partial Regex Build();
    [GeneratedRegex("^/r/([a-z0-9-]{1,32})$")] private static partial Regex Reports();
    [GeneratedRegex("^/r/([a-z0-9-]{1,32})(\\?after=(0|[1-9][0-9]*)|/[1-9][0-9]*)$")] private static partial Regex Some();

    public static Route Of(HttpMessage request) {
        var t = request.Target;
        (string Name, Regex Pattern, string[] Allow)[] routes = [
            ("head", Head(), ["GET", "PUT"]),
            ("object", Object(), ["GET", "HEAD", "PUT"]),
            ("build", Build(), ["GET", "PUT"]),
            ("reports", Reports(), ["GET", "POST"]),
            ("reports", Some(), ["GET"]),
        ];
        foreach (var (name, pattern, allow) in routes) {
            var m = pattern.Match(t);
            if (m.Success) {
                if (!allow.Contains(request.Method)) {
                    throw new Refusal("CHN06", $"{request.Method} is not allowed on {t}; use {string.Join(", ", allow)}") { Allowed = allow };
                }
                return new Route(name, m.Groups[1].Value);
            }
        }
        throw new Refusal("CHN05", $"{t} is not a channel path (/c/<channel>/head, /o/<hash>, /d/<build_key>, /r/<channel>, /r/<channel>/<n>); fix the path");
    }
}

/// <summary>A build association (spec/channel.md §5), signed by a publishing machine; bootstrap/Crypto checks it.</summary>
public sealed record BuildAssociation(string Channel, Digest Key, Product Image, Product Interface, Seq<Product> Shaders, Digest Signer, string Signature) {
    public string SigningInput {
        get {
            var sb = new StringBuilder($"puck-build 1\nchannel {Channel}\nkey {Key}\nimage {Image.Hash} {Image.Size}\ninterface {Interface.Hash} {Interface.Size}\n");
            foreach (var s in Shaders) {
                sb.Append($"shader {s.Hash} {s.Size}\n");
            }
            return sb.Append($"signer {Signer}\n").ToString();
        }
    }

    public string Text => SigningInput + $"signature {P384Signature.Scheme} {Signature}\n";

    public static BuildAssociation Parse(string text) {
        var c = new Lines.Cursor(Lines.Split(text, "build association"), "build association");
        var b = ReadBody(c) with { Signature = Lines.Signed(c.Take("signature", 2), "the build association's signature") };
        c.End();
        Require.That(b.Text == text, "REL01", "build association line 1 is not canonical; write the build association as spec/channel.md §5 shows");
        return b;
    }

    public static BuildAssociation ParseBody(string text) {
        var c = new Lines.Cursor(Lines.Split(text, "build association"), "build association");
        var b = ReadBody(c);
        c.End();
        Require.That(b.SigningInput == text, "REL01", "build association line 1 is not canonical; write the build association as spec/channel.md §5 shows");
        return b;
    }

    static BuildAssociation ReadBody(Lines.Cursor c) {
        c.Exact("puck-build 1");
        var channel = c.Take("channel", 1)[0];
        Require.That(Lines.Channel().IsMatch(channel), "REL05", $"channel name '{channel}' is not 1 to 32 of a-z, 0-9 and -; rename the channel");
        var key = Lines.Hash(c.Take("key", 1)[0]);
        var image = c.Take("image", 2);
        var iface = c.Take("interface", 2);
        var shaders = new List<Product>();
        while (c.PeekKey == "shader") {
            var f = c.Take("shader", 2);
            shaders.Add(new Product(Lines.Hash(f[0]), Lines.Number(f[1])));
        }
        Lines.Sorted(shaders.Select(s => s.Hash.ToString()), "shader");
        return new BuildAssociation(channel, key, new Product(Lines.Hash(image[0]), Lines.Number(image[1])), new Product(Lines.Hash(iface[0]), Lines.Number(iface[1])),
            shaders.ToArray(), Lines.Hash(c.Take("signer", 1)[0]), "");
    }
}
