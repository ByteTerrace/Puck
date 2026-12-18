using System.Text;
using Puck.Formats;

namespace Puck.Laws;

public static partial class VectorFiles {
    static IEnumerable<(string, string)> ReadHttp(byte[] bytes, IReadOnlyDictionary<string, string> expect) {
        var m = HttpMessage.Decode(bytes, expect.ContainsKey("in.head-response"));
        Assert.Bytes(bytes, m.Encode(), "message re-encoded");
        yield return V("start", m.StartLine);
        if (m.IsRequest) {
            var r = ChannelRoute.Of(m);
            yield return V("route", $"{r.Endpoint} {r.Key}");
        }
        foreach (var name in new[] { "ETag", "If-Match", "If-None-Match", "Prefer", "Range", "Content-Range" }) {
            if (m.Header(name) is { } v) {
                yield return V(name.ToLowerInvariant(), v);
            }
        }
        yield return V("body-length", m.Body.Length);
    }

    static partial void RegisterChannel() {
        Reader("channel", ReadHttp);
        Source(ChannelVectors);
    }

    static IEnumerable<Vector> ChannelVectors() {
        const string D = "channel";
        const string Host = "channel.lan:7311";
        var m1 = Releases.First;
        var m2 = Releases.Second;
        var text = (string s) => Encoding.ASCII.GetBytes(s);
        var etag1 = $"\"{m1.Name}\"";
        var etag2 = $"\"{m2.Name}\"";
        var plain = ("Content-Type", "text/plain; charset=us-ascii");
        var octet = ("Content-Type", "application/octet-stream");
        var image = Images.Hello.Encode();
        var imageHash = Digest.Of(image);
        Vector Ok(string name, HttpMessage m, string meaning, bool headResponse = false) {
            var inputs = headResponse ? new[] { ("in.head-response", "yes") } : [];
            return new Vector(D, name, m.Encode(), meaning, "accept") { Inputs = inputs, Values = [.. ReadHttp(m.Encode(), inputs.ToDictionary(p => p.Item1, p => p.Item2))] };
        }
        yield return Ok("head-get", HttpMessage.Request("GET", "/c/test/head", [("Host", Host)]), "a node asks for channel test's head");
        yield return Ok("head-200", HttpMessage.Response(200, "OK", [plain, ("ETag", etag1)], text(m1.Text)), "the head: release/manifest-1, its name as the ETag");
        yield return Ok("head-poll", HttpMessage.Request("GET", "/c/test/head", [("Host", Host), ("If-None-Match", etag1), ("Prefer", "wait=25")]), "the long-poll: 'tell me when the head is not manifest-1', waiting up to 25 s (RFC 9110 §13.1.2, RFC 7240 §4.3)");
        yield return Ok("head-304", new HttpMessage("HTTP/1.1 304 Not Modified", new[] { ("ETag", etag1), ("Preference-Applied", "wait=25") }, []), "the wait passed with no new head; a 304 carries no Content-Length (RFC 9110 §8.6)");
        yield return Ok("head-200-new", HttpMessage.Response(200, "OK", [plain, ("ETag", etag2)], text(m2.Text)), "the long-poll woken by release/manifest-2");
        yield return Ok("head-put", HttpMessage.Request("PUT", "/c/test/head", [("Host", Host), plain, ("If-Match", etag1)], text(m2.Text)), "publishing manifest-2 by compare-and-swap on manifest-1 (RFC 9110 §13.1.1)");
        yield return Ok("head-put-200", HttpMessage.Response(200, "OK", [("ETag", etag2), ("Content-Length", "0")]), "the swap succeeded: manifest-2 is the head");
        yield return Ok("head-put-412", HttpMessage.Response(412, "Precondition Failed", [("ETag", etag2), ("Content-Length", "0")]), "another publisher got there first: the head is manifest-2, so recompose and retry");
        yield return Ok("head-put-first", HttpMessage.Request("PUT", "/c/test/head", [("Host", Host), plain, ("If-None-Match", "*")], text(m1.Text)), "the channel's first release: only if it has no head");
        yield return Ok("head-put-201", HttpMessage.Response(201, "Created", [("ETag", etag1), ("Content-Length", "0")]), "the first release created the channel's head (RFC 9110 §9.3.4)");
        yield return Ok("object-get", HttpMessage.Request("GET", $"/o/{imageHash}", [("Host", Host)]), "fetching image/hello by its hash");
        yield return Ok("object-200", HttpMessage.Response(200, "OK", [octet, ("ETag", $"\"{imageHash}\""), ("Cache-Control", "public, max-age=31536000, immutable")], image), "the object's bytes, immutable (RFC 8246)");
        yield return Ok("object-range", HttpMessage.Request("GET", $"/o/{imageHash}", [("Host", Host), ("Range", "bytes=0-127")]), "the first 128 bytes: the image's header");
        yield return Ok("object-206", HttpMessage.Response(206, "Partial Content", [octet, ("Content-Range", $"bytes 0-127/{image.Length}")], image[..128]), "the range (RFC 9110 §14)");
        yield return Ok("object-head", HttpMessage.Request("HEAD", $"/o/{imageHash}", [("Host", Host)]), "is the object present, and how big");
        yield return Ok("object-head-200", HttpMessage.Response(200, "OK", [octet, ("Content-Length", image.Length.ToString())]), "present: the length, no body", headResponse: true);
        yield return Ok("object-put", HttpMessage.Request("PUT", $"/o/{imageHash}", [("Host", Host), octet], image), "pushing an object; the server re-hashes it");
        yield return Ok("object-put-422", HttpMessage.Response(422, "Unprocessable Content", [plain], text("the bytes hash to another name; push the bytes that hash to the name in the path\n")), "bytes that do not hash to the path's name are refused");
        var build = Releases.Build;
        yield return Ok("build-get", HttpMessage.Request("GET", $"/d/{build.Key}", [("Host", Host)]), "asking whether a build_key's outputs exist");
        yield return Ok("build-200", HttpMessage.Response(200, "OK", [plain], text(build.Text)), "the signed build association (release/build)");
        var report = Encoding.ASCII.GetBytes(new Report(Slice.World, new Digest(Enumerable.Repeat((byte)2, 32).ToArray()), 0, m2.Name, Plans.Constant.Hash, true, 301, "").Text(new byte[Schemes.SignerSignatureBytes]));
        yield return Ok("report-post", HttpMessage.Request("POST", "/r/test", [("Host", Host), plain], report), "the slice's authority reports slice-constant accepted at tick 301");
        yield return Ok("report-201", HttpMessage.Response(201, "Created", [("Location", "/r/test/1"), ("Content-Length", "0")]), "report number 1");
        yield return Ok("report-get", HttpMessage.Request("GET", "/r/test?after=0", [("Host", Host), ("Prefer", "wait=25")]), "a joiner reads the reports after 0, waiting for one if none");
        yield return Ok("report-200", HttpMessage.Response(200, "OK", [plain], [.. text($"report 1 {report.Length}\n"), .. report]), "report 1, framed by its number and length");

        Vector Bad(string name, byte[] bytes, string code, string meaning) => new(D, name, bytes, meaning, $"refuse {code}") { Defect = meaning };
        var get = HttpMessage.Request("GET", "/c/test/head", [("Host", Host)]).Encode();
        yield return Bad("refuse-truncated", get[..^2], "CHN01", "a request without its final blank line");
        yield return Bad("refuse-version", text("GET /c/test/head HTTP/1.0\r\nHost: channel.lan\r\n\r\n"), "CHN02", "an HTTP/1.0 request line");
        yield return Bad("refuse-header", text("GET /c/test/head HTTP/1.1\r\nHost channel.lan\r\n\r\n"), "CHN03", "a header line without its colon");
        yield return Bad("refuse-chunked", text("PUT /o/" + imageHash + " HTTP/1.1\r\nHost: channel.lan\r\nTransfer-Encoding: chunked\r\n\r\n0\r\n\r\n"), "CHN04", "a chunked body");
        yield return Bad("refuse-path", text("GET /objects/abc HTTP/1.1\r\nHost: channel.lan\r\n\r\n"), "CHN05", "a path the channel does not have");
        yield return Bad("refuse-method", text("POST /o/" + imageHash + " HTTP/1.1\r\nHost: channel.lan\r\nContent-Length: 0\r\n\r\n"), "CHN06", "POST to an object, which takes GET, HEAD and PUT");
        yield return Bad("refuse-large", text("GET /c/test/head HTTP/1.1\r\nHost: channel.lan\r\nX-Pad: " + new string('a', 9000) + "\r\n\r\n"), "CHN07", "a header block over 8 KiB");
    }
}
