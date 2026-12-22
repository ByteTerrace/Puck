using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Formats;

public sealed record Role(string Platform, Digest Hash, ulong Size);
public sealed record Product(Digest Hash, ulong Size);

/// <summary>Parses canonical LF-terminated ASCII line records with fixed keys in strict order.</summary>
static partial class Lines {
    [GeneratedRegex("^[a-z0-9-]{1,32}$")]
    public static partial Regex Channel();

    public static List<string> Split(string text, string kind) {
        for (var i = 0; i < text.Length; i++) {
            var c = text[i];
            if (c is '\r' or '\t' or '\x7F' || c > 0x7E || (c < 0x20 && c != '\n')) {
                throw new Refusal("REL09", $"Invalid control or non-ASCII character at line {text[..i].Count(x => x == '\n') + 1} of {kind}. Use LF-terminated printable ASCII.");
            }
        }
        Require.That(text.EndsWith('\n'), "REL02", $"{kind} is missing its trailing LF newline. Add one.");
        var lines = text[..^1].Split('\n').ToList();
        for (var i = 0; i < lines.Count; i++) {
            Require.That(lines[i].Length > 0 && !lines[i].EndsWith(' '), "REL09", $"Empty line or trailing space at line {i + 1} of {kind}. Remove blank lines and trailing spaces.");
        }
        return lines;
    }

    public static Digest Hash(string text) => Digest.Parse(text, "REL03", "hash");

    public static ulong Number(string text) {
        var ok = text.Length > 0 && text.All(char.IsAsciiDigit) && (text == "0" || text[0] != '0') && ulong.TryParse(text, CultureInfo.InvariantCulture, out _);
        Require.That(ok, "REL04", $"Invalid decimal `u64` value `{text}`. Use digits without leading zeros.");
        return ulong.Parse(text, CultureInfo.InvariantCulture);
    }

    static string Field(string[] fields, int bytes, string what) {
        Require.That(fields[0] == P384Signature.Scheme, "REL18", $"Unsupported scheme `{fields[0]}` for {what}; expected `{P384Signature.Scheme}`");
        var hex = fields[1];
        Require.That(hex.Length == 2 * bytes && Hex.IsLower(hex), "REL03", $"Expected {2 * bytes} lowercase hex digits ({bytes} bytes for `{P384Signature.Scheme}`), found `{(hex.Length > 80 ? hex[..80] + "..." : hex)}`");
        return hex;
    }

    public static string Keyed(string[] fields, string what) {
        var hex = Field(fields, P384Signature.PublicKeySize, what);
        P384Signature.CheckPoint(Convert.FromHexString(hex));
        return hex;
    }

    public static string Signed(string[] fields, string what) {
        var hex = Field(fields, P384Signature.Size, what);
        P384Signature.CheckRelease(Convert.FromHexString(hex));
        return hex;
    }

    public sealed class Cursor(List<string> lines, string kind) {
        int at;
        public bool More => at < lines.Count;
        /// <summary>Gets the 1-based line number of the line most recently consumed.</summary>
        public int Line => at;
        public string? PeekKey => at < lines.Count ? lines[at].Split(' ')[0] : null;

        public string[] Take(string key, int fields) {
            Require.That(at < lines.Count, "REL02", $"{kind} ended before expected `{key}` line");
            var parts = lines[at].Split(' ');
            Require.That(parts[0] == key && parts.Length == fields + 1, "REL01", $"Line {at + 1} of {kind} is `{lines[at]}`; expected `{key}` with {fields} {(fields == 1 ? "field" : "fields")}");
            at++;
            return parts[1..];
        }

        public void Exact(string line) {
            Require.That(at < lines.Count && lines[at] == line, "REL01", $"Line {at + 1} of {kind} is missing or incorrect (found `{(at < lines.Count ? lines[at] : "")}`); expected `{line}`");
            at++;
        }

        public void End() => Require.That(at == lines.Count, "REL01", $"Unexpected line {at + 1} in {kind}: `{(at < lines.Count ? lines[at] : "")}`. Expected end of record.");
    }

    public static void Sorted(IEnumerable<string> keys, string what) {
        string? prev = null;
        foreach (var k in keys) {
            Require.That(prev is null || string.CompareOrdinal(prev, k) < 0, "REL06", $"{what} entries are unsorted or duplicate `{k}`. Sort and deduplicate them.");
            prev = k;
        }
    }
}

/// <summary>Represents a release manifest record (signatures are verified by <c>Puck.Crypto</c>).</summary>
public sealed record Manifest(string Channel, ulong Sequence, Digest Parent, Seq<Role> Stubs, Seq<Role> Nodes, Seq<Role> Worlds, Seq<Product> Objects, Digest Signer, string Signature) {
    public static readonly string[] Platforms = ["linux", "win"];
    /// <summary>Gets the maximum number of worlds allowed in a manifest (matching the per-launch limit).</summary>
    public const int MostWorlds = 120;

    public string SigningInput {
        get {
            var sb = new StringBuilder();
            sb.Append("puck-release 1\n");
            sb.Append($"channel {Channel}\nsequence {Sequence}\nparent {Parent}\n");
            foreach (var s in Stubs) { sb.Append($"stub {s.Platform} {s.Hash} {s.Size}\n"); }
            foreach (var n in Nodes) { sb.Append($"node {n.Platform} {n.Hash} {n.Size}\n"); }
            foreach (var w in Worlds) { sb.Append($"world {w.Platform} {w.Hash} {w.Size}\n"); }
            foreach (var o in Objects) { sb.Append($"object {o.Hash} {o.Size}\n"); }
            sb.Append($"signer {Signer}\n");
            return sb.ToString();
        }
    }

    public string Text => SigningInput + $"signature {P384Signature.Scheme} {Signature}\n";
    public Digest Name => Digest.Of(Encoding.ASCII.GetBytes(Text));

    public static Manifest Parse(string text) {
        var c = new Lines.Cursor(Lines.Split(text, "manifest"), "manifest");
        c.Exact("puck-release 1");
        var channel = c.Take("channel", 1)[0];
        Require.That(Lines.Channel().IsMatch(channel), "REL05", $"Invalid channel name `{channel}`: must be 1..=32 characters of `a-z`, `0-9`, or `-`");
        var sequence = Lines.Number(c.Take("sequence", 1)[0]);
        var parent = Lines.Hash(c.Take("parent", 1)[0]);
        Require.That(sequence >= 1 && (sequence == 1) == parent.IsZero, "REL08", $"Invalid sequence {sequence} and parent digest {parent}: sequences start at 1 with 64 zeros; later sequences require a non-zero parent.");
        List<Role> RoleLines(string key, bool platform) {
            var list = new List<Role>();
            while (c.PeekKey == key) {
                var f = c.Take(key, 3);
                if (platform) {
                    Require.That(Platforms.Contains(f[0]), "REL07", $"Unknown platform `{f[0]}` on manifest `{key}` line. Supported platforms: `win`, `linux`.");
                } else {
                    Require.That(f[0].Length is >= 1 and <= 64, "REL01", $"Manifest line {c.Line} family `{f[0]}` must be 1..=64 bytes");
                }
                list.Add(new Role(f[0], Lines.Hash(f[1]), Lines.Number(f[2])));
            }
            Lines.Sorted(list.Select(r => r.Platform), key);
            return list;
        }
        var stubs = RoleLines("stub", true);
        var nodes = RoleLines("node", true);
        var worlds = RoleLines("world", false);
        Require.That(worlds.Count <= MostWorlds, "REL32", $"Manifest lists {worlds.Count} worlds, exceeding the limit of {MostWorlds}. Release fewer worlds.");
        var objects = new List<Product>();
        while (c.PeekKey == "object") {
            var f = c.Take("object", 2);
            objects.Add(new Product(Lines.Hash(f[0]), Lines.Number(f[1])));
        }
        Lines.Sorted(objects.Select(o => o.Hash.ToString()), "object");
        var signer = Lines.Hash(c.Take("signer", 1)[0]);
        var signature = Lines.Signed(c.Take("signature", 2), "the manifest's signature");
        c.End();
        var m = new Manifest(channel, sequence, parent, stubs.ToArray(), nodes.ToArray(), worlds.ToArray(), objects.ToArray(), signer, signature);
        var roles = m.Stubs.Concat(m.Nodes).Concat(m.Worlds).Select(r => r.Hash.ToString()).ToHashSet();
        foreach (var o in m.Objects) {
            Require.That(!roles.Contains(o.Hash.ToString()), "REL06", $"Object digest {o.Hash} is already listed as a stub, node, or world entry. Remove the duplicate object line.");
        }
        Require.That(m.Text == text, "REL01", "Manifest text is not in canonical form.");
        return m;
    }

    /// <summary>Validates that this manifest belongs to <paramref name="channel"/>, throwing <c>REL31</c> otherwise.</summary>
    public void IsOf(string channel) => Require.That(Channel == channel, "REL31", $"Manifest `{Name}` belongs to channel `{Channel}`, expected `{channel}`. Refuse the response and report the mismatch.");

    public enum Outcome { Accept, Resume, Walk }

    /// <summary>
    /// Compares this manifest against the last verified manifest: returns <see cref="Outcome.Resume"/> if identical,
    /// <see cref="Outcome.Accept"/> if it is the direct successor, or <see cref="Outcome.Walk"/> if ahead by more than one sequence.
    /// </summary>
    /// <remarks>Throws <c>REL16</c> if a different manifest has the same or a lower sequence or <c>REL15</c> on a broken parent chain (fork).</remarks>
    public Outcome Follows(Digest lastName, ulong lastSequence) {
        if (Name == lastName) {
            return Outcome.Resume;
        }
        Require.That(Sequence > lastSequence, "REL16", $"Manifest sequence {Sequence} must exceed {lastSequence} for a different manifest.");
        if (Sequence == lastSequence + 1) {
            Require.That(Parent == lastName, "REL15", $"Manifest sequence {Sequence} parent {Parent} does not match last verified manifest {lastName}. Refuse the fork and report it.");
            return Outcome.Accept;
        }
        return Outcome.Walk;
    }
}

/// <summary>Represents a release signer certificate.</summary>
public sealed record Certificate(string Key, Seq<string> Channels, ulong NotAfter, string Root, string Signature) {
    public string SigningInput => $"puck-cert 1\nkey {P384Signature.Scheme} {Key}\nchannels {string.Join(',', Channels)}\nnot-after {NotAfter}\nroot {P384Signature.Scheme} {Root}\n";
    public string Text => SigningInput + $"signature {P384Signature.Scheme} {Signature}\n";
    public Digest Name => Digest.Of(Encoding.ASCII.GetBytes(Text));

    public static Certificate Parse(string text) {
        var c = new Lines.Cursor(Lines.Split(text, "certificate"), "certificate");
        c.Exact("puck-cert 1");
        var key = Lines.Keyed(c.Take("key", 2), "the certificate's key");
        var channels = c.Take("channels", 1)[0].Split(',');
        foreach (var ch in channels) {
            Require.That(Lines.Channel().IsMatch(ch), "REL05", $"Invalid channel name `{ch}`: must be 1..=32 characters of `a-z`, `0-9`, or `-`");
        }
        Lines.Sorted(channels, "channels");
        var notAfter = Lines.Number(c.Take("not-after", 1)[0]);
        var root = Lines.Keyed(c.Take("root", 2), "the certificate's root");
        var signature = Lines.Signed(c.Take("signature", 2), "the certificate's signature");
        c.End();
        var cert = new Certificate(key, channels, notAfter, root, signature);
        Require.That(cert.Text == text, "REL01", "Certificate text is not in canonical form.");
        return cert;
    }

    /// <summary>Validates root match, channel authorization, and expiration without verifying the cryptographic signature.</summary>
    public void Allows(string stubRoot, string channel, ulong now) {
        Require.That(Root == stubRoot, "REL11", $"Certificate {Name} root {Root[..16]}... does not match the stub's root key. Check the certificate and stub pairing.");
        Require.That(Channels.Contains(channel), "REL12", $"Certificate `{Name}` authorizes channels `[{string.Join(", ", Channels)}]`, not `{channel}`. Check whether `{channel}` is the intended channel.");
        Require.That(now <= NotAfter, "REL13", $"Certificate {Name} expired at {NotAfter}. Issue a new certificate.");
    }
}
