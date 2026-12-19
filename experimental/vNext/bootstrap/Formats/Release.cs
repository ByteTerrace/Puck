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

    public static List<string> Split(string text, string kind, bool utf8 = false) {
        for (var i = 0; i < text.Length; i++) {
            var c = text[i];
            if (c is '\r' or '\t' or '\x7F' || (!utf8 && c > 0x7E) || (c < 0x20 && c != '\n')) {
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

    static string Field(string[] fields, int bytes, string what) {
        Require.That(fields[0] == P384Signature.Scheme, "REL18", $"{what} names the scheme '{fields[0]}', but v1 uses '{P384Signature.Scheme}' there; write the scheme spec/release.md names");
        var hex = fields[1];
        Require.That(hex.Length == 2 * bytes && Hex.IsLower(hex), "REL03", $"'{(hex.Length > 80 ? hex[..80] + "..." : hex)}' is not {2 * bytes} lowercase hex digits ({bytes} bytes of {P384Signature.Scheme}); write it as hex");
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
        /// <summary>The number of the line taken last.</summary>
        public int Line => at;
        public string? PeekKey => at < lines.Count ? lines[at].Split(' ')[0] : null;

        public string[] Take(string key, int fields) => Take(key, fields, fields);

        /// <summary>The fields of a line that may leave its last ones out.</summary>
        public string[] Take(string key, int least, int most) {
            Require.That(at < lines.Count, "REL02", $"{kind} ends without its {key} line; add it");
            var parts = lines[at].Split(' ');
            Require.That(parts[0] == key && parts.Length > least && parts.Length <= most + 1, "REL01", $"{kind} line {at + 1} is '{lines[at]}' but must be '{key}' with {(least == most ? "" : $"{least} to ")}{most} field{(most == 1 ? "" : "s")}; write the {kind} as spec/release.md shows");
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

/// <summary>A release manifest (spec/release.md §1). The signature is carried, not checked: bootstrap/Crypto checks it.</summary>
public sealed record Manifest(string Channel, ulong Sequence, Digest Parent, Seq<Role> Stubs, Seq<Role> Nodes, Seq<Role> Worlds, Seq<Product> Objects, Digest Signer, string Signature) {
    public static readonly string[] Platforms = ["linux", "win"];
    /// <summary>The worlds one launch takes, and so the most a manifest lists.</summary>
    public const int MostWorlds = 48;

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
                } else {
                    Require.That(f[0].Length is >= 1 and <= 64, "REL01", $"manifest line {c.Line} is '{key} {f[0]} {f[1]} {f[2]}' but must be '{key}' with a family of 1 to 64 bytes, a hash and a size; write the manifest as spec/release.md shows");
                }
                list.Add(new Role(f[0], Lines.Hash(f[1]), Lines.Number(f[2])));
            }
            Lines.Sorted(list.Select(r => r.Platform), key);
            return list;
        }
        var stubs = RoleLines("stub", true);
        var nodes = RoleLines("node", true);
        var worlds = RoleLines("world", false);
        Require.That(worlds.Count <= MostWorlds, "REL32", $"the manifest lists {worlds.Count} worlds, and one launch takes {MostWorlds}; release fewer");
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
            Require.That(!roles.Contains(o.Hash.ToString()), "REL06", $"object lines are not sorted or repeat '{o.Hash}'; sort them and list each once (a role line's product is not an object too)");
        }
        Require.That(m.Text == text, "REL01", "manifest line 1 is not canonical; write the manifest as spec/release.md shows");
        return m;
    }

    /// <summary>spec/release.md §3 step 1: a head is of the channel it was asked for.</summary>
    public void IsOf(string channel) => Require.That(Channel == channel, "REL31", $"head {Name} is of channel '{Channel}', not '{channel}'; the server answers for another channel, so refuse it and report");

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
            Require.That(Lines.Channel().IsMatch(ch), "REL05", $"channel name '{ch}' is not 1 to 32 of a-z, 0-9 and -; rename the channel");
        }
        Lines.Sorted(channels, "channels");
        var notAfter = Lines.Number(c.Take("not-after", 1)[0]);
        var root = Lines.Keyed(c.Take("root", 2), "the certificate's root");
        var signature = Lines.Signed(c.Take("signature", 2), "the certificate's signature");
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

/// <summary>A world this machine created: the nonce drawn at its genesis, and the identity it then has for good (spec/input.md §1).</summary>
public sealed record InstalledWorld(string Family, string Nonce, Digest World) {
    public string Line => $"world {Family} {Nonce} {World}\n";
}

/// <summary>The checkpoint an installed world resumes from (spec/release.md §4, spec/input.md §4).</summary>
public sealed record InstalledCheckpoint(Digest World, Digest Checkpoint) {
    /// <summary>The checkpoint <see cref="Checkpoint"/> continued, or zero.</summary>
    public Digest Older { get; init; } = Digest.Zero;

    /// <summary>A newer one that was refused when the world went on from the older, or zero.</summary>
    public Digest Aside { get; init; } = Digest.Zero;

    public string Line => $"checkpoint {World} {Checkpoint}{(Older.IsZero && Aside.IsZero ? "" : $" {Older}")}{(Aside.IsZero ? "" : $" {Aside}")}\n";
}

/// <summary>The install record (spec/release.md §4).</summary>
public sealed partial record InstallRecord(string Channel, Digest Active, Digest Previous, Digest Trial, int Attempts, Digest Manifest, ulong Sequence, Seq<InstalledWorld> Worlds) {
    /// <summary>The channel server the stub asks for heads, a.b.c.d:port, or null: a record without one runs offline.</summary>
    public string? Server { get; init; }

    /// <summary>The release whose stub is the trial, or was rolled back: the manifest's name and its sequence. <see cref="Manifest"/> stays the active stub's until the trial is promoted.</summary>
    public (Digest Manifest, ulong Sequence)? Tried { get; init; }

    /// <summary>The installed worlds' checkpoints, sorted by WorldId, each naming a world line's.</summary>
    public Seq<InstalledCheckpoint> Checkpoints { get; init; } = Seq<InstalledCheckpoint>.Empty;

    public string Text => Sealed($"puck-install 1\nchannel {Channel}\n{(Server is null ? "" : $"server {Server}\n")}active {Active}\nprevious {Previous}\ntrial {Trial}\nattempts {Attempts}\nmanifest {Manifest}\nsequence {Sequence}\n{(Tried is { } t ? $"tried {t.Manifest} {t.Sequence}\n" : "")}"
        + string.Concat(Worlds.Select(w => w.Line)) + string.Concat(Checkpoints.Select(c => c.Line)));

    /// <summary>
    /// The lines of a record with the one after them that says what they hash to; where they have one already, it is made anew. A byte changed, lost or
    /// added anywhere shows there, before a word of the record is used.
    /// </summary>
    public static string Sealed(string lines) {
        var end = lines.EndsWith('\n') ? lines[..^1].LastIndexOf('\n') + 1 : lines.Length;
        var own = lines[end..].StartsWith("record ", StringComparison.Ordinal) ? lines[..end] : lines;
        return $"{own}record {Digest.Of(System.Text.Encoding.UTF8.GetBytes(own))}\n";
    }

    [System.Text.RegularExpressions.GeneratedRegex("^(25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])(\\.(25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])){3}:([1-9][0-9]{0,4})$")]
    private static partial System.Text.RegularExpressions.Regex Address();

    public static InstallRecord Parse(string text) {
        try {
            Require.That(text == Sealed(text), "REL17", "the install record is damaged: its last line must be 'record' and the SHA-256 of the lines before it; put back a copy of it");
            var c = new Lines.Cursor(Lines.Split(text[..^72], "install record", utf8: true), "install record");
            c.Exact("puck-install 1");
            var channel = c.Take("channel", 1)[0];
            Require.That(Lines.Channel().IsMatch(channel), "REL05", $"channel name '{channel}' is not 1 to 32 of a-z, 0-9 and -; rename the channel");
            string? server = null;
            if (c.PeekKey == "server") {
                server = c.Take("server", 1)[0];
                Require.That(Address().IsMatch(server) && int.Parse(server[(server.IndexOf(':') + 1)..], System.Globalization.CultureInfo.InvariantCulture) <= 65535, "REL17",
                    $"'{server}' is not an IPv4 address and port, a.b.c.d:port; write the channel server as the stub reaches it");
            }
            var r = new InstallRecord(channel, Lines.Hash(c.Take("active", 1)[0]), Lines.Hash(c.Take("previous", 1)[0]), Lines.Hash(c.Take("trial", 1)[0]),
                (int)Math.Min(Lines.Number(c.Take("attempts", 1)[0]), 3), Lines.Hash(c.Take("manifest", 1)[0]), Lines.Number(c.Take("sequence", 1)[0]), Seq<InstalledWorld>.Empty);
            if (c.PeekKey == "tried") {
                var f = c.Take("tried", 2);
                r = r with { Tried = (Lines.Hash(f[0]), Lines.Number(f[1])) };
            }
            var worlds = new List<InstalledWorld>();
            while (c.PeekKey == "world") {
                var f = c.Take("world", 3);
                Require.That(f[1].Length == 32 && Hex.IsLower(f[1]), "REL03", $"'{f[1]}' is not 32 lowercase hex digits; write the world's 16-byte nonce as 32 characters 0-9a-f");
                Require.That(f[0].All(x => x > ' ') && System.Text.Encoding.UTF8.GetByteCount(f[0]) is >= 1 and <= BootWorld.MostFamily, "REL17", $"the family '{f[0]}' is not 1 to {BootWorld.MostFamily} bytes without a space; write it as the plan names it");
                worlds.Add(new InstalledWorld(f[0], f[1], Lines.Hash(f[2])));
            }
            Require.That(worlds.Count <= 120 && worlds.DistinctBy(w => w.World).Count() == worlds.Count, "REL17", $"the {worlds.Count} world lines are more than 120, or two name one world; each has a WorldId of its own");
            byte[]? prevWorld = null;
            foreach (var w in worlds) {
                var key = Encoding.UTF8.GetBytes($"{w.Family} {w.Nonce}");
                Require.That(prevWorld is null || prevWorld.AsSpan().SequenceCompareTo(key) < 0, "REL06", $"world lines are not sorted or repeat '{w.Family} {w.Nonce}'; sort them and list each once");
                prevWorld = key;
            }
            var checkpoints = new List<InstalledCheckpoint>();
            while (c.PeekKey == "checkpoint") {
                var f = c.Take("checkpoint", 2, 4);
                var world = Lines.Hash(f[0]);
                Require.That(f.Skip(1).Select(Lines.Hash).ToArray() is var k && !k[0].IsZero && (k.Length == 1 || !k[^1].IsZero), "REL17", $"checkpoint line of world {f[0]} must name its checkpoint, and leave out zeros at its end; write 'checkpoint <WorldId> <hash> [<hash> [<hash>]]'");
                Require.That(worlds.Any(w => w.World == world), "REL17", $"checkpoint line names world {f[0]}, which no world line has; a checkpoint is an installed world's");
                checkpoints.Add(new InstalledCheckpoint(world, k[0]) { Older = k.ElementAtOrDefault(1), Aside = k.ElementAtOrDefault(2) });
            }
            Lines.Sorted(checkpoints.Select(k => k.World.ToString()), "checkpoint");
            r = r with { Worlds = worlds.ToArray(), Server = server, Checkpoints = checkpoints.ToArray() };
            c.End();
            Require.That(r.Attempts is 0 or 1 or 2 && (r.Attempts == 0 || !r.Trial.IsZero) && !r.Active.IsZero, "REL17", "install record line 6 is the attempts, 0, 1 or 2 (0 without a trial), and the active stub is not zero; write the record as spec/release.md §4 shows");
            return r;
        } catch (Refusal x) when (x.Code == "REL01") {
            throw new Refusal("REL17", x.Text.Replace("install record line", "install record line", StringComparison.Ordinal).Replace("spec/release.md shows", "spec/release.md §4 shows", StringComparison.Ordinal));
        }
    }

    /// <summary>What the selector launches, and the record it writes first (spec/release.md §4).</summary>
    public (Digest Launch, bool Trial, InstallRecord Next) Select() => !Trial.IsZero && Attempts < 2
        ? (Trial, true, this with { Attempts = Attempts + 1 })
        : (Active, false, this with { Trial = Digest.Zero, Attempts = 0 });

    /// <summary>The record a healthy trial writes.</summary>
    public InstallRecord Healthy() => this with { Previous = Active, Active = Trial, Trial = Digest.Zero, Attempts = 0, Manifest = Tried?.Manifest ?? Manifest, Sequence = Tried?.Sequence ?? Sequence, Tried = null };
}
