using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>A byte vector: one instance of a format, accepted or refused (spec/vectors/README.md).</summary>
public sealed record Vector(string Dir, string Name, byte[] Bytes, string Meaning, string Expect, bool Text = false) {
    public (string Key, string Value)[] Values { get; init; } = [];
    /// <summary>Inputs the reader needs beside the bytes (a world id, a tick, a layout's vector name).</summary>
    public (string Key, string Value)[] Inputs { get; init; } = [];
    public string? Defect { get; init; }
}

/// <summary>
/// Randomized signatures change on every signing. Keep a complete record (and thus its content address)
/// only when its canonical signing input still matches the model and its signature verifies.
/// Ordinary vector laws still compare the file with the result. Only --write-vectors writes it.
/// </summary>
public sealed record SignedVector(string Dir, string Name, bool Text, byte[] Input, Func<byte[], byte[]> Verify, Func<byte[]> Sign) {
    public byte[] Bytes() {
        var path = Path.Combine(Paths.Vectors, Dir, Name + (Text ? ".txt" : ".hex"));
        if (File.Exists(path)) {
            try {
                var bytes = Text ? File.ReadAllBytes(path) : Hex.ReadVector(File.ReadAllText(path));
                // Skip obsolete records before looking up the signer named by the new model.
                if (bytes.AsSpan().StartsWith(Input) && Verify(bytes).AsSpan().SequenceEqual(Input)) {
                    return bytes;
                }
            } catch (Refusal) {
                // Invalid record or signature. Regenerate from the model.
            }
        }
        var signed = Sign();
        Assert.Bytes(Input, Verify(signed), $"{Dir}/{Name} signing input");
        return signed;
    }
}

/// <summary>
/// The byte vectors: generated from models by the writers in bootstrap/Formats, written with --write-vectors, and
/// checked by one law each. Each format contributes its vectors and its reader (<see cref="Readers"/>).
/// </summary>
public static partial class VectorFiles {
    /// <summary>Every format's reader: decodes the bytes (refusing as the spec says) and gives the derived values.</summary>
    static readonly Dictionary<string, Func<byte[], IReadOnlyDictionary<string, string>, IEnumerable<(string Key, string Value)>>> Readers = new(StringComparer.Ordinal);

    static readonly List<Func<IEnumerable<Vector>>> Sources = [];

    static List<Vector>? all;
    public static IReadOnlyList<Vector> All => all ??= [.. Sources.SelectMany(s => s())];

    static VectorFiles() {
        RegisterLayout();
        RegisterState();
        RegisterAbi();
        RegisterBoot();
        RegisterImage();
        RegisterPlan();
        RegisterInput();
        RegisterFrame();
        RegisterRelease();
        RegisterChannel();
    }

    static partial void RegisterLayout();
    static partial void RegisterState();
    static partial void RegisterAbi();
    static partial void RegisterBoot();
    static partial void RegisterImage();
    static partial void RegisterPlan();
    static partial void RegisterInput();
    static partial void RegisterFrame();
    static partial void RegisterRelease();
    static partial void RegisterChannel();

    static void Reader(string dir, Func<byte[], IReadOnlyDictionary<string, string>, IEnumerable<(string, string)>> read) => Readers[dir] = read;
    static void Reader(string dir, Func<byte[], IEnumerable<(string, string)>> read) => Readers[dir] = (b, _) => read(b);
    static void Source(Func<IEnumerable<Vector>> make) => Sources.Add(make);

    public static int WriteGenerated() {
        var n = 0;
        foreach (var v in All) {
            var dir = Path.Combine(Paths.Vectors, v.Dir);
            Directory.CreateDirectory(dir);
            var data = v.Text ? v.Bytes : new UTF8Encoding(false).GetBytes(HexText(v));
            File.WriteAllBytes(Path.Combine(dir, v.Name + (v.Text ? ".txt" : ".hex")), data);
            File.WriteAllText(Path.Combine(dir, v.Name + ".expect"), ExpectText(v), new UTF8Encoding(false));
            n += 2;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Trace.Path)!);
        File.WriteAllText(Trace.Path, Trace.Text(), new UTF8Encoding(false));
        Directory.CreateDirectory(Path.GetDirectoryName(ProductLaws.NamesPath)!);
        File.WriteAllText(ProductLaws.NamesPath, ProductLaws.NamesText(), new UTF8Encoding(false));
        Directory.CreateDirectory(GpuCallLaws.Directory);
        File.WriteAllText(Path.Combine(GpuCallLaws.Directory, "sessions.txt"), GpuCallLaws.Recorded(), new UTF8Encoding(false));
        File.WriteAllText(AbiLaws.HostPath, AbiLaws.HostText(), new UTF8Encoding(false));
        VectorIndex.Write();
        return n + 5;
    }

    static string HexText(Vector v) {
        var sb = new StringBuilder();
        sb.Append("# ").Append(v.Meaning).Append('\n');
        if (v.Defect is not null) {
            sb.Append("# defect: ").Append(v.Defect).Append('\n');
        }
        sb.Append("# ").Append(v.Bytes.Length).Append(" bytes; the comment after each line is the offset of its first byte\n");
        for (var i = 0; i < v.Bytes.Length; i += 16) {
            var line = v.Bytes.AsSpan(i, Math.Min(16, v.Bytes.Length - i));
            var hex = string.Join(' ', line.ToArray().Select(b => b.ToString("x2")));
            sb.Append(hex.PadRight(48)).Append("# ").Append(i.ToString("x4")).Append('\n');
        }
        return sb.ToString();
    }

    static string ExpectText(Vector v) {
        var sb = new StringBuilder();
        sb.Append("meaning: ").Append(v.Meaning).Append('\n');
        if (v.Defect is not null) {
            sb.Append("defect: ").Append(v.Defect).Append('\n');
        }
        sb.Append("expect: ").Append(v.Expect).Append('\n');
        if (v.Expect == "accept") {
            sb.Append("sha256: ").Append(Digest.Of(v.Bytes)).Append('\n');
        }
        foreach (var (k, value) in v.Inputs) {
            sb.Append(k).Append(": ").Append(value).Append('\n');
        }
        foreach (var (k, value) in v.Values) {
            sb.Append(k).Append(": ").Append(value).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>One law per vector file on disk, and one that every generated vector is on disk unchanged.</summary>
    [LawSource]
    public static IEnumerable<Law> Laws() {
        foreach (var dir in Directory.GetDirectories(Paths.Vectors).Order(StringComparer.Ordinal)) {
            var name = Path.GetFileName(dir);
            foreach (var expect in Directory.GetFiles(dir, "*.expect").Order(StringComparer.Ordinal)) {
                var stem = Path.GetFileNameWithoutExtension(expect);
                yield return new Law($"{name}/{stem}", () => Check(name, stem, expect));
            }
        }
        yield return new Law("vectors/complete", Complete);
    }

    static Dictionary<string, string> ReadExpect(string path) {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(path)) {
            if (line.Length == 0) {
                continue;
            }
            var colon = line.IndexOf(": ", StringComparison.Ordinal);
            Assert.True(colon > 0, $"{path}: '{line}' is not 'key: value'");
            map[line[..colon]] = line[(colon + 2)..];
        }
        return map;
    }

    static void Check(string dir, string stem, string expectPath) {
        var expect = ReadExpect(expectPath);
        Assert.True(expect.ContainsKey("meaning") && expect.ContainsKey("expect"), $"{expectPath} needs meaning: and expect:");
        var hex = Path.Combine(Path.GetDirectoryName(expectPath)!, stem + ".hex");
        var txt = Path.Combine(Path.GetDirectoryName(expectPath)!, stem + ".txt");
        var bytes = File.Exists(hex) ? Hex.ReadVector(File.ReadAllText(hex)) : File.ReadAllBytes(txt);
        var generated = All.FirstOrDefault(v => v.Dir == dir && v.Name == stem);
        if (generated is not null) {
            Assert.Bytes(generated.Bytes, bytes, $"{dir}/{stem} on disk against its generator (rerun --write-vectors if the change is intended)");
        }
        Assert.True(Readers.TryGetValue(dir, out var read), $"no reader for vectors in {dir}");
        var outcome = expect["expect"];
        if (outcome == "accept") {
            if (expect.TryGetValue("sha256", out var sha)) {
                Assert.Equal(sha, Digest.Of(bytes).ToString(), $"{dir}/{stem} sha256");
            }
            var values = read!(bytes, expect).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            foreach (var (key, want) in expect) {
                if (key is "meaning" or "expect" or "sha256" or "defect" || key.StartsWith("in.", StringComparison.Ordinal)) {
                    continue;
                }
                Assert.True(values.TryGetValue(key, out var got), $"{dir}/{stem}: the reader gives no '{key}'");
                Assert.Equal(want, got, $"{dir}/{stem} {key}");
            }
        } else {
            Assert.True(outcome.StartsWith("refuse ", StringComparison.Ordinal), $"{expectPath}: expect is '{outcome}'");
            var code = outcome["refuse ".Length..];
            Assert.Refuses(code, () => read!(bytes, expect).ToList(), $"{dir}/{stem}");
        }
    }

    static void Complete() {
        foreach (var v in All) {
            var path = Path.Combine(Paths.Vectors, v.Dir, v.Name + ".expect");
            Assert.True(File.Exists(path), $"generated vector {v.Dir}/{v.Name} is not on disk; run the laws with --write-vectors");
            var onDisk = File.ReadAllText(path);
            Assert.Equal(ExpectText(v), onDisk.ReplaceLineEndings("\n"), $"{v.Dir}/{v.Name}.expect against its generator (rerun --write-vectors if the change is intended)");
        }
        foreach (var dir in Directory.GetDirectories(Paths.Vectors)) {
            var name = Path.GetFileName(dir);
            if (!Readers.ContainsKey(name)) {
                continue;  // table vectors (fixed/, abi/, chain/) are checked by their own laws
            }
            foreach (var expect in Directory.GetFiles(dir, "*.expect")) {
                var stem = Path.GetFileNameWithoutExtension(expect);
                Assert.True(All.Any(v => v.Dir == name && v.Name == stem), $"{name}/{stem} is on disk but no generator makes it; add it to Vectors or delete it");
            }
        }
    }

    // Helpers for the format sources.
    static (string, string) V(string key, object value) => (key, value.ToString()!);

    /// <summary>A refusal vector: <paramref name="good"/> with one defect applied.</summary>
    static Vector Refused(string dir, string name, byte[] good, Action<byte[]> defect, string code, string meaning, string describe) {
        var b = (byte[])good.Clone();
        defect(b);
        return new Vector(dir, name, b, meaning, $"refuse {code}") { Defect = describe };
    }

    static Vector RefusedBytes(string dir, string name, byte[] bytes, string code, string meaning, string describe) =>
        new(dir, name, bytes, meaning, $"refuse {code}") { Defect = describe };

    static void PutU32(byte[] b, int at, uint v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
    static void PutU64(byte[] b, int at, ulong v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(at), v);
    static void PutU16(byte[] b, int at, ushort v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at), v);
}
