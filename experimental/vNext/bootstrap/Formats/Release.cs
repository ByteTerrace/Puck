using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Formats;

public sealed record Role(string Platform, Digest Hash, ulong Size);
public sealed record Product(Digest Hash, ulong Size);

/// <summary>Canonical line-based text (spec/release.md): ASCII, LF, fixed keys in a fixed order.</summary>
static partial class Lines {
    [GeneratedRegex("^[a-z0-9-]{1,32}$")]
    public static partial Regex Channel();

    public static List<string> Split(string text, string kind) {
        for (var i = 0; i < text.Length; i++) {
            var c = text[i];
            if (c is '\r' or '\t' || c > 0x7E || (c < 0x20 && c != '\n')) {
                throw new Refusal("REL09", $"the text has a CR, a tab, trailing space or non-ASCII byte at line {text[..i].Count(x => x == '\n') + 1}; write LF-terminated ASCII");
            }
        }
        Require.That(text.EndsWith('\n'), "REL02", $"{kind} ends without its final newline; add it");
        var lines = text[..^1].Split('\n').ToList();
        for (var i = 0; i < lines.Count; i++) {
            Require.That(lines[i].Length > 0 && !lines[i].EndsWith(' '), "REL09", $"the text has a CR, a tab, trailing space or non-ASCII byte at line {i + 1}; write LF-terminated ASCII");
        }
        return lines;
    }

    public static Digest Hash(string text) => Digest.Parse(text, "REL03", "hash");

    public static ulong Number(string text) {
        var ok = text.Length > 0 && text.All(char.IsAsciiDigit) && (text == "0" || text[0] != '0') && ulong.TryParse(text, CultureInfo.InvariantCulture, out _);
        Require.That(ok, "REL04", $"'{text}' is not a decimal without leading zeros; write the number plainly");
        return ulong.Parse(text, CultureInfo.InvariantCulture);
    }

    /// <summary>A line's two fields, a scheme and its bytes in hex: the scheme must be the one the line takes (REL18),
    /// the hex exactly its size (REL03).</summary>
    public static string Keyed(string[] fields, string scheme, int bytes, string what) {
        Require.That(fields[0] == scheme, "REL18", $"{what} names the scheme '{fields[0]}', but v1 uses '{scheme}' there; write the scheme spec/release.md names");
        var hex = fields[1];
        Require.That(hex.Length == 2 * bytes && Hex.IsLower(hex), "REL03", $"'{(hex.Length > 80 ? hex[..80] + "..." : hex)}' is not {2 * bytes} lowercase hex digits ({bytes} bytes of {scheme}); write it as hex");
        return hex;
    }

    /// <summary>A signature line's two fields: the scheme (REL18), then the signature's hex in the scheme's shape (REL03).</summary>
    public static string Signed(string[] fields, string scheme, string what) {
        Require.That(fields[0] == scheme, "REL18", $"{what} names the scheme '{fields[0]}', but v1 uses '{scheme}' there; write the scheme spec/release.md names");
        var hex = fields[1];
        Require.That(hex.Length % 2 == 0 && Hex.IsLower(hex) && Schemes.IsSignature(scheme, Convert.FromHexString(hex)), "REL03",
            $"'{(hex.Length > 80 ? hex[..80] + "..." : hex)}' is not a {scheme} signature ({Schemes.PqBytes(scheme)} bytes, then a DER ECDSA signature of {Schemes.EcdsaMin} to {Schemes.EcdsaMax} bytes) in lowercase hex; write it as hex");
        return hex;
    }

    public sealed class Cursor(List<string> lines, string kind) {
        int at;
        public bool More => at < lines.Count;
        public string? PeekKey => at < lines.Count ? lines[at].Split(' ')[0] : null;

        public string[] Take(string key, int fields) {
            Require.That(at < lines.Count, "REL02", $"{kind} ends without its {key} line; add it");
            var parts = lines[at].Split(' ');
            Require.That(parts[0] == key && parts.Length == fields + 1, "REL01", $"{kind} line {at + 1} is '{lines[at]}' but must be '{key}' with {fields} field{(fields == 1 ? "" : "s")}; write the {kind} as spec/release.md shows");
            at++;
            return parts[1..];
        }

        public void Exact(string line) {
            Require.That(at < lines.Count && lines[at] == line, "REL01", $"{kind} line {at + 1} is '{(at < lines.Count ? lines[at] : "")}' but must be '{line}'; write the {kind} as spec/release.md shows");
            at++;
        }

        public void End() => Require.That(at == lines.Count, "REL01", $"{kind} line {at + 1} is '{(at < lines.Count ? lines[at] : "")}' but must be the end; write the {kind} as spec/release.md shows");
    }

    public static void Sorted(IEnumerable<string> keys, string what) {
        string? prev = null;
        foreach (var k in keys) {
            Require.That(prev is null || string.CompareOrdinal(prev, k) < 0, "REL06", $"{what} lines are not sorted or repeat '{k}'; sort them and list each once");
            prev = k;
        }
    }
}

/// <summary>
/// The signature schemes (spec/release.md): composites at NIST category 5, each valid only if both halves verify. Signers
/// and nodes are draft-ietf-lamps-pq-composite-sigs-15's id-MLDSA87-ECDSA-P384-SHA512; the owner's root is SLH-DSA-SHA2-256s
/// with ECDSA P-384 in the same construction. A signature is the post-quantum half, fixed in size, then one canonical DER
/// Ecdsa-Sig-Value (RFC 3279 §2.2.3) of 8 to 104 bytes; each signed text names its scheme.
/// </summary>
public static class Schemes {
    public const string Signer = "mldsa87-ecdsa-p384-sha512";
    public const int SignerKeyBytes = 2689;
    public const int SignerPqBytes = 4627;
    public const string Root = "slhdsa256s-ecdsa-p384-sha512";
    public const int RootKeyBytes = 161;
    public const int RootPqBytes = 29792;
    public const int EcdsaMin = 8, EcdsaMax = 104;

    public static int PqBytes(string scheme) => scheme switch {
        Signer => SignerPqBytes,
        Root => RootPqBytes,
        _ => -1,
    };

    /// <summary>Whether the bytes have the scheme's shape: its post-quantum half, then one canonical DER ECDSA signature.</summary>
    public static bool IsSignature(string scheme, ReadOnlySpan<byte> bytes) {
        var pq = PqBytes(scheme);
        return pq > 0 && bytes.Length >= pq + EcdsaMin && bytes.Length <= pq + EcdsaMax && IsEcdsaDer(bytes[pq..]);
    }

    /// <summary>A placeholder for a text not yet signed: zeros, then the DER of r = s = 0 (well formed, never valid).</summary>
    public static byte[] Unsigned(string scheme) => [.. new byte[PqBytes(scheme)], 0x30, 0x06, 0x02, 0x01, 0x00, 0x02, 0x01, 0x00];
    public static string UnsignedHex(string scheme) => Convert.ToHexStringLower(Unsigned(scheme));

    /// <summary>SEQUENCE { INTEGER r, INTEGER s } in DER: short lengths, each integer non-negative, minimal and at most 49
    /// bytes (P-384's order is 48 bytes, plus a zero byte before a set high bit), nothing after.</summary>
    static bool IsEcdsaDer(ReadOnlySpan<byte> d) {
        if (d.Length < 2 || d[0] != 0x30 || d[1] >= 0x80 || d[1] != d.Length - 2) {
            return false;
        }
        var at = 2;
        for (var i = 0; i < 2; i++) {
            if (at + 2 > d.Length || d[at] != 0x02) {
                return false;
            }
            int n = d[at + 1];
            if (n == 0 || n > 49 || at + 2 + n > d.Length) {
                return false;
            }
            var v = d.Slice(at + 2, n);
            if ((v[0] & 0x80) != 0 || (n > 1 && v[0] == 0 && (v[1] & 0x80) == 0)) {
                return false;
            }
            at += 2 + n;
        }
        return at == d.Length;
    }
}

/// <summary>A release manifest (spec/release.md §1). The signature is carried, not checked: bootstrap/Crypto checks it.</summary>
public sealed record Manifest(string Channel, ulong Sequence, Digest Parent, Seq<Role> Stubs, Seq<Role> Nodes, Seq<Role> Worlds, Seq<Product> Objects, Digest Signer, string Signature) {
    public static readonly string[] Platforms = ["linux", "win"];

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

    public string Text => SigningInput + $"signature {Schemes.Signer} {Signature}\n";
    public Digest Name => Digest.Of(Encoding.ASCII.GetBytes(Text));

    public static Manifest Parse(string text) {
        var c = new Lines.Cursor(Lines.Split(text, "manifest"), "manifest");
        c.Exact("puck-release 1");
        var channel = c.Take("channel", 1)[0];
        Require.That(Lines.Channel().IsMatch(channel), "REL05", $"channel name '{channel}' is not 1 to 32 of a-z, 0-9 and -; rename the channel");
        var sequence = Lines.Number(c.Take("sequence", 1)[0]);
        var parent = Lines.Hash(c.Take("parent", 1)[0]);
        Require.That(sequence >= 1 && (sequence == 1) == parent.IsZero, "REL08", "sequence 1 must have parent 64 zeros, and a later sequence a non-zero parent; fix the parent");
        List<Role> RoleLines(string key, bool platform) {
            var list = new List<Role>();
            while (c.PeekKey == key) {
                var f = c.Take(key, 3);
                if (platform) {
                    Require.That(Platforms.Contains(f[0]), "REL07", $"the manifest's {key} lines name an unknown platform '{f[0]}'; v1 has win and linux");
                }
                list.Add(new Role(f[0], Lines.Hash(f[1]), Lines.Number(f[2])));
            }
            Lines.Sorted(list.Select(r => r.Platform), key);
            return list;
        }
        var stubs = RoleLines("stub", true);
        var nodes = RoleLines("node", true);
        var worlds = RoleLines("world", false);
        var objects = new List<Product>();
        while (c.PeekKey == "object") {
            var f = c.Take("object", 2);
            objects.Add(new Product(Lines.Hash(f[0]), Lines.Number(f[1])));
        }
        Lines.Sorted(objects.Select(o => o.Hash.ToString()), "object");
        var signer = Lines.Hash(c.Take("signer", 1)[0]);
        var signature = Lines.Signed(c.Take("signature", 2), Schemes.Signer, "the manifest's signature");
        c.End();
        var m = new Manifest(channel, sequence, parent, stubs.ToArray(), nodes.ToArray(), worlds.ToArray(), objects.ToArray(), signer, signature);
        var roles = m.Stubs.Concat(m.Nodes).Concat(m.Worlds).Select(r => r.Hash.ToString()).ToHashSet();
        foreach (var o in m.Objects) {
            Require.That(!roles.Contains(o.Hash.ToString()), "REL06", $"object lines are not sorted or repeat '{o.Hash}'; sort them and list each once (a role line's product is not an object too)");
        }
        Require.That(m.Text == text, "REL01", "manifest line 1 is not canonical; write the manifest as spec/release.md shows");
        return m;
    }

    public enum Outcome { Accept, Resume, Walk }

    /// <summary>
    /// spec/release.md §3 step 3 against the last verified manifest: accept the next one, resume an identical one,
    /// or walk parents back (more than one ahead); anything else is REL15 or REL16.
    /// </summary>
    public Outcome Follows(Digest lastName, ulong lastSequence) {
        if (Name == lastName) {
            return Outcome.Resume;
        }
        Require.That(Sequence > lastSequence, "REL16", $"head {Sequence} is not after the last verified {lastSequence}; a channel never goes back, so refuse it");
        if (Sequence == lastSequence + 1) {
            Require.That(Parent == lastName, "REL15", $"head {Sequence} does not reach the last verified manifest {lastName} through its parents; the channel forked, so refuse it and report");
            return Outcome.Accept;
        }
        return Outcome.Walk;
    }
}

/// <summary>A signer certificate (spec/release.md §2).</summary>
/// <summary>A signer certificate (spec/release.md §2): a signer's composite key the owner's composite root vouches for, both in hex.</summary>
public sealed record Certificate(string Key, Seq<string> Channels, ulong NotAfter, string Root, string Signature) {
    public string SigningInput => $"puck-cert 1\nkey {Schemes.Signer} {Key}\nchannels {string.Join(',', Channels)}\nnot-after {NotAfter}\nroot {Schemes.Root} {Root}\n";
    public string Text => SigningInput + $"signature {Schemes.Root} {Signature}\n";
    public Digest Name => Digest.Of(Encoding.ASCII.GetBytes(Text));

    public static Certificate Parse(string text) {
        var c = new Lines.Cursor(Lines.Split(text, "certificate"), "certificate");
        c.Exact("puck-cert 1");
        var key = Lines.Keyed(c.Take("key", 2), Schemes.Signer, Schemes.SignerKeyBytes, "the certificate's key");
        var channels = c.Take("channels", 1)[0].Split(',');
        foreach (var ch in channels) {
            Require.That(Lines.Channel().IsMatch(ch), "REL05", $"channel name '{ch}' is not 1 to 32 of a-z, 0-9 and -; rename the channel");
        }
        Lines.Sorted(channels, "channels");
        var notAfter = Lines.Number(c.Take("not-after", 1)[0]);
        var root = Lines.Keyed(c.Take("root", 2), Schemes.Root, Schemes.RootKeyBytes, "the certificate's root");
        var signature = Lines.Signed(c.Take("signature", 2), Schemes.Root, "the certificate's signature");
        c.End();
        var cert = new Certificate(key, channels, notAfter, root, signature);
        Require.That(cert.Text == text, "REL01", "certificate line 1 is not canonical; write the certificate as spec/release.md shows");
        return cert;
    }

    /// <summary>The checks of §3 step 2 that need no signature: root, channel, expiry.</summary>
    public void Allows(string stubRoot, string channel, ulong now) {
        Require.That(Root == stubRoot, "REL11", $"certificate {Name} is signed by root {Root[..16]}..., not this stub's root; sign it with the owner's root");
        Require.That(Channels.Contains(channel), "REL12", $"certificate {Name} may sign {string.Join(",", Channels)}, not '{channel}'; issue a certificate for the channel");
        Require.That(now <= NotAfter, "REL13", $"certificate {Name} expired at {NotAfter}; issue a new certificate");
    }
}

/// <summary>The install record (spec/release.md §4).</summary>
public sealed record InstallRecord(string Channel, Digest Active, Digest Previous, Digest Trial, int Attempts, Digest Manifest, ulong Sequence) {
    public string Text => $"puck-install 1\nchannel {Channel}\nactive {Active}\nprevious {Previous}\ntrial {Trial}\nattempts {Attempts}\nmanifest {Manifest}\nsequence {Sequence}\n";

    public static InstallRecord Parse(string text) {
        try {
            var c = new Lines.Cursor(Lines.Split(text, "install record"), "install record");
            c.Exact("puck-install 1");
            var channel = c.Take("channel", 1)[0];
            Require.That(Lines.Channel().IsMatch(channel), "REL05", $"channel name '{channel}' is not 1 to 32 of a-z, 0-9 and -; rename the channel");
            var r = new InstallRecord(channel, Lines.Hash(c.Take("active", 1)[0]), Lines.Hash(c.Take("previous", 1)[0]), Lines.Hash(c.Take("trial", 1)[0]),
                (int)Lines.Number(c.Take("attempts", 1)[0]), Lines.Hash(c.Take("manifest", 1)[0]), Lines.Number(c.Take("sequence", 1)[0]));
            c.End();
            Require.That(r.Attempts is 0 or 1 && (r.Attempts == 0 || !r.Trial.IsZero) && !r.Active.IsZero, "REL17", "install record line 6 is the attempts, 0 or 1 (1 only with a trial), and the active stub is not zero; write the record as spec/release.md §4 shows");
            return r;
        } catch (Refusal x) when (x.Code == "REL01") {
            throw new Refusal("REL17", x.Text.Replace("install record line", "install record line", StringComparison.Ordinal).Replace("spec/release.md shows", "spec/release.md §4 shows", StringComparison.Ordinal));
        }
    }

    /// <summary>What the selector launches, and the record it writes first (spec/release.md §4).</summary>
    public (Digest Launch, bool Trial, InstallRecord Next) Select() => !Trial.IsZero && Attempts == 0
        ? (Trial, true, this with { Attempts = 1 })
        : (Active, false, this with { Trial = Digest.Zero, Attempts = 0 });

    /// <summary>The record a healthy trial writes.</summary>
    public InstallRecord Healthy() => this with { Previous = Active, Active = Trial, Trial = Digest.Zero, Attempts = 0 };
}
