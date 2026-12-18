using Puck.Formats;
using Puck.Laws;
using Puck.Pir;

namespace Puck.SpecProbe;

internal static class Compare {
    internal static byte[] Bytes(string name) =>
        Hex.ReadVector(File.ReadAllText(Path.Combine(Paths.Vectors, name + ".hex")));

    static IEnumerable<string> Image(byte[] bytes) {
        var p = Pkm.Decode(bytes);
        yield return p.Interface.ToString();
        yield return p.BuildKey.ToString();
        yield return $"{p.ConstRva} {p.BindingRva} {p.Extent} {p.UnwindRva} {p.UnwindCount}";
        foreach (var i in p.Imports) yield return $"import {i.Interface} {i.Signature} {(uint)i.Kind} {i.Ordinal}";
        foreach (var e in p.Exports) yield return $"export {e.Ordinal} {e.Offset} {e.Size} {e.Signature}";
        yield return Convert.ToHexStringLower(p.Text);
        yield return Convert.ToHexStringLower(p.Const);
        foreach (var r in p.Unwind()) yield return $"row {r.Begin} {r.End} {r.Info}";
    }

    static IEnumerable<string> Input(byte[] bytes, string? name, string? state, string? peer) {
        var t = TickInput.Decode(bytes);
        if (name != null) {
            var p = Plans.Named(name);
            var ports = state?.Split(' ').Select(s => s.Split(':')).ToDictionary(a => ushort.Parse(a[0]));
            t.Check(p, Plans.Layouts, ports == null ? null :
                i => new EventState(Digest.Parse(peer!, "LAW", "peer"), ulong.Parse(ports[i][1]), ulong.Parse(ports[i][2])));
        }
        yield return $"{t.Tick} {t.Switch?.ToString() ?? "none"}";
        foreach (var r in t.Routes) yield return $"route {r.Port} {r.World}";
        foreach (var c in t.Commands) yield return $"command {c.Seat} {Convert.ToHexStringLower(c.Bytes)}";
        foreach (var s in t.Samples) yield return $"sample {s.Port} {s.Sender} {s.SenderTick} {Convert.ToHexStringLower(s.Bytes)}";
        foreach (var e in t.Events) yield return $"event {e.Port} {e.Sender} {e.Seq} {Convert.ToHexStringLower(e.Bytes)}";
        foreach (var a in t.Acks) yield return $"ack {a.Port} {a.Floor}";
    }

    static (string Outcome, string Fields) Read(IEnumerable<string> fields) {
        try { return ("accept", string.Join('\n', fields)); }
        catch (InvalidDataException e) { return ("refuse " + e.Message, ""); }
        catch (Refusal r) { return ("refuse " + r.Code, ""); }
    }

    [LawSource]
    static IEnumerable<Law> Files() {
        foreach (var dir in new[] { "image", "input" }) {
            foreach (var file in Directory.GetFiles(Path.Combine(Paths.Vectors, dir), "*.hex")) {
                var name = dir + "/" + Path.GetFileNameWithoutExtension(file);
                yield return new Law("probe/" + name, () => {
                    var expect = File.ReadLines(Path.ChangeExtension(file, ".expect")).Select(l => l.Split(": ", 2))
                        .ToDictionary(a => a[0], a => a[1]);
                    var plan = expect.GetValueOrDefault("in.plan");
                    var state = expect.GetValueOrDefault("in.port-state");
                    var peer = expect.GetValueOrDefault("in.peer");
                    var b = Bytes(name);
                    var independent = Read(dir == "image" ? Decode.Image(b) : Decode.Input(b, plan, state, peer));
                    Assert.Equal(expect["expect"], independent.Outcome, "from spec");
                    Assert.Equal(independent, Read(dir == "image" ? Image(b) : Input(b, plan, state, peer)), "Formats");
                });
            }
        }
    }

    [Law("probe/pir-hand")]
    static void Hand() {
        var text = File.ReadAllText(Path.Combine(Paths.Root, "design", "probes-spec", "hand.pir"));
        var module = Parser.Parse(text);
        Verifier.Verify(module);
        var printed = Printer.Print(module);
        var again = Parser.Parse(printed);
        Verifier.Verify(again);
        Assert.Equal(printed, Printer.Print(again), "stable PIR");
        PirRunLaws.CheckTick(again);
    }

    [Law("probe/image-import-extent")]
    static void ImportExtent() {
        var b = Bytes("image/answer");
        b.AsSpan(104, 4).Fill(255);
        Assert.Equal(Read(Decode.Image(b)), Read(Image(b)), "extent for 2^32 - 1 import slots");
    }

    [Law("probe/image-short-magic")]
    static void ShortMagic() {
        var b = Bytes("image/answer")[..7];
        Assert.Equal(Read(Decode.Image(b)), Read(Image(b)), "truncated version");
    }

    [Law("probe/input-sample-axis")]
    static void Axis() {
        var b = Bytes("input/ports");
        b[105] = 0;
        b[106] = 128;
        const string state = "0:3:0 1:2:6";
        var peer = Convert.ToHexStringLower(b.AsSpan(13, 32));
        Assert.Equal(Read(Decode.Input(b, "ports", state, peer)), Read(Input(b, "ports", state, peer)), "sample x = -32768");
    }

    [Law("probe/ports-typed-export")]
    static void Exports() {
        foreach (var export in Plans.Ports.Exports)
            Assert.Equal((uint)Plans.Layouts(export.Layout).Size, export.Size, export.Key);
    }

    [Law("probe/ports-read-stick")]
    static void ReadStick() {
        var p = Plans.Ports;
        Assert.Equal(p.Ports[2].Offset + 40, p.Blocks[1].Reads[0], "visitor record after sender and tick");
    }

    [Law("probe/checkpoint-tick")]
    static void CheckpointTick() {
        var cp = Checkpoint.Decode(Bytes("checkpoint/slice"));
        var lease = Lease.DecodeBody(Bytes("lease/transfer-body"));
        Assert.Equal(lease.Previous, Digest.Of(Bytes("lease/genesis")), "successor names the complete signed lease");
        var snapshot = Bytes("state/slice-tick300");
        Assert.Equal(cp.Snapshot, Digest.Of(snapshot), "snapshot digest");
        Assert.Equal(cp.State, StateHash.Compute(cp.World, cp.Tick, Plans.Slice.SimPlan, snapshot), "snapshot state");
        Assert.Equal(cp.Tick + 1, lease.FromTick, "transfer cut");
        Assert.Equal(lease.Checkpoint, Digest.Of(cp.Encode()), "lease checkpoint digest");
        var tick = File.ReadLines(Trace.Path).Single(l => l.StartsWith($"tick {cp.Tick} ", StringComparison.Ordinal));
        Assert.True(tick.Contains($"chain {cp.Chain} state {cp.State}", StringComparison.Ordinal), "checkpoint differs from recorded tick");
    }
}
