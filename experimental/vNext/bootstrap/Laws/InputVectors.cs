using System.Buffers.Binary;
using System.Text;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>The slice's recorded run: TickInputs, chains and state hashes (spec/input.md, spec/layout.md §9).</summary>
public static class Trace {
    public const int Ticks = 600;
    public const int SwitchAt = 301;

    public static TickInput Input(int tick) {
        var (x, y) = PirRunLaws.Stick(tick);
        var bytes = new byte[6];
        BinaryPrimitives.WriteInt16LittleEndian(bytes, x);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2), y);
        var commands = bytes.AsSpan().IndexOfAnyExcept((byte)0) >= 0 ? new[] { new Command(0, bytes) } : [];
        return new TickInput((ulong)tick, tick == SwitchAt ? Plans.Constant.Hash : null, Seq<Route>.Empty, commands, Seq<Sample>.Empty, Seq<Event>.Empty, Seq<Ack>.Empty);
    }

    /// <summary>Runs the slice from genesis: plan Slice, then Constant from the switch; one line per tick.</summary>
    public static string Text(Action<Checkpoint, byte[]>? capture = null) {
        var sb = new StringBuilder();
        sb.Append("# The slice's golden trace (spec/input.md §3, spec/layout.md §9): world, genesis, then one line per tick:\n");
        sb.Append("#   tick <t> epoch <e> plan <plan hash> input <TickInput hex> chain <chain_t> state <state_t> pos <x> <y> vel <x> <y>\n");
        sb.Append("# The stick is PirRunLaws.Stick; at tick 301 the input switches to plan/slice-constant (accel 0.006), whose arena\n");
        sb.Append("# digest is the slice's, so the state carries by identity. pos and vel are raw fixed values. Generated; law chain/slice-trace.\n");
        var plan = Plans.Slice;
        var arena = Arena.Genesis(plan, Slice.Layout, Slice.World);
        var chain = Chain.Genesis(Slice.World, plan.Hash);
        sb.Append($"world {Slice.World}\n");
        sb.Append($"genesis plan {plan.Hash} chain {chain} state {StateHash.Compute(Slice.World, 0, plan.SimPlan, arena)}\n");
        long[] pos = [0, 0], vel = [0, 0];
        for (var t = 1; t <= Ticks; t++) {
            var input = Input(t);
            if (input.Switch is { } next) {
                plan = next == Plans.Constant.Hash ? Plans.Constant : throw new InvalidOperationException();
            }
            arena.AsSpan(0, 6).Clear();
            foreach (var c in input.Commands) {
                c.Bytes.CopyTo(arena, (int)plan.Seats[c.Seat].Offset);
            }
            var x = BinaryPrimitives.ReadInt16LittleEndian(arena);
            var y = BinaryPrimitives.ReadInt16LittleEndian(arena.AsSpan(2));
            Slice.Tick(pos, vel, x, y, plan == Plans.Constant ? "0.006" : Slice.Accel);
            for (var k = 0; k < 2; k++) {
                BinaryPrimitives.WriteInt64LittleEndian(arena.AsSpan(64 + 8 * k), pos[k]);
                BinaryPrimitives.WriteInt64LittleEndian(arena.AsSpan(80 + 8 * k), vel[k]);
            }
            var bytes = input.Encode();
            chain = Chain.Next(chain, Slice.World, 0, (ulong)t, plan.Hash, bytes);
            var state = StateHash.Compute(Slice.World, (ulong)t, plan.SimPlan, arena);
            if (t == SwitchAt - 1 && capture != null)
                capture(new Checkpoint(Slice.World, 0, (ulong)t, chain, plan.Hash, state, Digest.Of(arena)), arena.ToArray());
            sb.Append($"tick {t} epoch 0 plan {plan.Hash} input {Convert.ToHexStringLower(bytes)} chain {chain} state {state} pos {pos[0]} {pos[1]} vel {vel[0]} {vel[1]}\n");
        }
        return sb.ToString();
    }

    public static string Path => System.IO.Path.Combine(Paths.Vectors, "chain", "slice-trace.txt");
}

public static partial class VectorFiles {
    static IEnumerable<(string, string)> ReadInput(byte[] bytes, IReadOnlyDictionary<string, string> expect) {
        var input = TickInput.Decode(bytes);
        Assert.Bytes(bytes, input.Encode(), "TickInput re-encoded");
        if (expect.TryGetValue("in.plan", out var planName)) {
            var plan = Plans.Named(planName);
            Func<ushort, EventState>? state = expect.TryGetValue("in.port-state", out var ps)
                ? port => ps.Split(' ').Select(x => x.Split(':')).Where(x => x[0] == port.ToString())
                    .Select(x => new EventState(Digest.Parse(expect["in.peer"], "LAW", "peer"), ulong.Parse(x[1]), ulong.Parse(x[2]))).First()
                : null;
            input.Check(plan, Plans.Layouts, state);
        }
        yield return V("tick", input.Tick);
        yield return V("switch", input.Switch?.ToString() ?? "none");
        yield return V("records", $"routes {input.Routes.Count} commands {input.Commands.Count} samples {input.Samples.Count} events {input.Events.Count} acks {input.Acks.Count}");
    }

    static partial void RegisterInput() {
        Reader("input", ReadInput);
        Reader("chain", (b, e) => {
            var plan = Plans.Named(e["in.plan"]).Hash;
            var world = Digest.Parse(e["in.world"], "LAW", "world");
            return [V("chain", Chain.Next(Chain.Genesis(world, plan), world, 0, 1, plan, b))];
        });
        Reader("recording", b => {
            var r = Recording.Decode(b);
            Assert.Bytes(b, r.Encode(), "recording re-encoded");
            return [V("world", r.World), V("ticks", r.Inputs.Count), V("commands", r.Inputs.Sum(i => i.Commands.Count))];
        });
        Reader("lease", (b, e) => {
            if (e.TryGetValue("in.record", out var form) && form == "signed") {
                var (lease, signer, signature) = Lease.Decode(b);
                Assert.Bytes(b, lease.Signed(signer, signature), "lease with signature");
                return [V("epoch", lease.Epoch), V("from-tick", lease.FromTick), V("signer", signer)];
            }
            var l = Lease.DecodeBody(b);
            Assert.Bytes(b, l.Body(), "lease body re-encoded");
            return [V("epoch", l.Epoch), V("from-tick", l.FromTick)];
        });
        Reader("checkpoint", b => {
            var c = Checkpoint.Decode(b);
            Assert.Bytes(b, c.Encode(), "checkpoint re-encoded");
            return [V("tick", c.Tick), V("state", c.State)];
        });
        Reader("prepare", (b, e) => {
            if (e.TryGetValue("in.record", out var form) && form == "signed") {
                var (prepare, signature) = Prepare.Decode(b);
                Assert.Bytes(b, prepare.Signed(signature), "prepare with signature");
                return [V("status", prepare.Status), V("reason", prepare.Reason.Length == 0 ? "none" : prepare.Reason)];
            }
            var p = Prepare.DecodeBody(b);
            Assert.Bytes(b, p.Body(), "prepare body re-encoded");
            return [V("status", p.Status), V("reason", p.Reason.Length == 0 ? "none" : p.Reason)];
        });
        Reader("report", b => {
            var (r, _) = Report.Decode(b);
            return [V("outcome", r.Accepted ? $"accepted {r.Tick}" : $"refused {(r.Tick?.ToString() ?? "prepare")}")];
        });
        Reader("state", (b, e) => {
            var plan = Plans.Named(e["in.plan"]);
            Arena.CheckRestore(plan, Plans.Layouts, b);
            return [V("state-hash", StateHash.Compute(Digest.Parse(e["in.world"], "LAW", "world"), ulong.Parse(e["in.tick"]), plan.SimPlan, b))];
        });
        Source(InputVectors);
    }

    static Vector In(string name, TickInput input, string plan, string meaning) =>
        new("input", name, input.Encode(), meaning, "accept") { Inputs = [("in.plan", plan)], Values = [.. ReadInput(input.Encode(), new Dictionary<string, string> { ["in.plan"] = plan })] };

    static readonly Lazy<byte[]> NodeKey = new(() => EcdsaP384.PublicKey(Releases.NodeSecret));
    static readonly Lazy<byte[]> AcceptedReport = new(() => SignedReport("accepted", Acceptance()));

    static Report Acceptance() => new(Slice.World, Digest.Of(NodeKey.Value), 0, Releases.Second.Name, Plans.Constant.Hash, true, 301, "");

    static byte[] SignedReport(string name, Report report) =>
        new SignedVector("report", name, true, Encoding.ASCII.GetBytes(report.SigningInput()), bytes => {
            var (r, signature) = Report.Decode(bytes);
            Signatures.Verify(r, signature, NodeKey.Value);
            return Encoding.ASCII.GetBytes(r.SigningInput());
        }, () => Encoding.ASCII.GetBytes(Signatures.Sign(report, Releases.NodeSecret))).Bytes();

    static IEnumerable<Vector> InputVectors() {
        var right = Trace.Input(1);
        (string, string)[] first = [("in.world", Slice.World.ToString()), ("in.plan", "slice")];
        yield return new Vector("chain", "first", right.Encode(), "first input after genesis at epoch 0", "accept") {
            Inputs = first, Values = [V("chain", Chain.Next(Chain.Genesis(Slice.World, Plans.Slice.Hash), Slice.World, 0, 1, Plans.Slice.Hash, right.Encode()))]
        };
        yield return new Vector("chain", "refuse-gap", (right with { Tick = 2 }).Encode(), "tick 2 immediately after genesis", "refuse INP11") {
            Inputs = first, Defect = "missing tick 1"
        };
        yield return In("slice-empty", TickInput.Empty(1), "slice", "tick 1 with nothing: no seat command (the stick is centred), no deliveries");
        yield return In("slice-right", right, "slice", "tick 1 of the trace: seat 0 (pad) full right, x = 32767, y = 0, no buttons");
        var buttons = right with { Tick = 2, Commands = new[] { new Command(0, [0x01, 0x80, 0x00, 0x40, 0x01, 0x00]) } };
        yield return In("slice-buttons", buttons, "slice", "tick 2: x = -32767, y = 16384, buttons = 1");
        yield return In("slice-spin", buttons with { Switch = Plans.Spin.Hash }, "slice-spin", "branch after slice-right: switch at tick 2 to the added spin field, then apply slice-buttons");
        yield return In("slice-switch", Trace.Input(Trace.SwitchAt), "slice-constant", "the trace's tick 301: the switch to plan/slice-constant by its full hash, then the stick");
        var stick = new byte[] { 0xFF, 0x7F, 0, 0, 0, 0 };
        var player = Digest.Of(Encoding.ASCII.GetBytes("a player world"));
        var all = new TickInput(9, null,
            new[] { new Route(0, player) },
            new[] { new Command(0, stick) },
            new[] { new Sample(2, player, 8, stick) },
            new[] { new Event(0, player, 4, new byte[] { 1, 2, 3 }), new Event(0, player, 5, new byte[] { 4 }) },
            new[] { new Ack(1, 3) });
        yield return new Vector("input", "ports", all.Encode(), "every record kind against plan/ports: a route for arrivals, a command, a sample on visitor (sent at the player's tick 8), events 4 and 5 on arrivals, an acknowledgement of 3 on departures", "accept") {
            Inputs = [("in.plan", "ports"), ("in.port-state", "0:3:0 1:2:6"), ("in.peer", player.ToString())],
            Values = [.. ReadInput(all.Encode(), new Dictionary<string, string> { ["in.plan"] = "ports", ["in.port-state"] = "0:3:0 1:2:6", ["in.peer"] = player.ToString() })],
        };

        Vector Bad(string name, byte[] bytes, string code, string meaning, string defect, params (string, string)[] inputs) =>
            new("input", name, bytes, meaning, $"refuse {code}") { Defect = defect,
                Inputs = inputs.Any(x => x.Item1 == "in.port-state") ? [.. inputs, ("in.peer", player.ToString())] : inputs };
        var r = right.Encode();
        yield return Bad("refuse-truncated", r[..12], "INP01", "slice-right cut inside its counts", "only the first 12 bytes");
        yield return Bad("refuse-flags", Set(r, b => b[8] = 2), "INP02", "flags with bit 1 set", "byte 8 is 2");
        yield return Bad("refuse-unsorted", (all with { Events = new[] { all.Events[1], all.Events[0] } }).Encode(), "INP03", "events out of seq order", "seq 5 before seq 4");
        yield return Bad("refuse-length", (right with { Commands = new[] { new Command(0, [1, 0, 0, 0]) } }).Encode(), "INP04", "a 4-byte command for a 6-byte Stick", "command length 4", ("in.plan", "slice"));
        yield return Bad("refuse-snorm", (right with { Commands = new[] { new Command(0, [0x00, 0x80, 0, 0, 0, 0]) } }).Encode(), "INP14", "x = -32768, which a quantizer never records (the axis is clamped to -32767)", "command x is 0x8000", ("in.plan", "slice"));
        yield return Bad("refuse-zero", (right with { Commands = new[] { new Command(0, new byte[6]) } }).Encode(), "INP05", "an all-zero command, which must be omitted", "command bytes all zero");
        yield return Bad("refuse-port", (all with { Samples = new[] { all.Samples[0] with { Port = 0 } } }).Encode(), "INP06", "a sample on port 0 (arrivals), an event port", "sample port 0", ("in.plan", "ports"), ("in.port-state", "0:3:0 1:2:6"));
        yield return Bad("refuse-sample-length", (all with { Samples = new[] { all.Samples[0] with { Bytes = [1, 2] } } }).Encode(), "INP07", "a 2-byte sample for a 6-byte record", "sample length 2", ("in.plan", "ports"), ("in.port-state", "0:3:0 1:2:6"));
        yield return Bad("refuse-sample-axis", (all with { Samples = new[] { all.Samples[0] with { Bytes = [0, 128, 0, 0, 0, 0] } } }).Encode(), "INP14", "an invalid Stick arriving as a sampled record", "sample x is -32768", ("in.plan", "ports"), ("in.port-state", "0:3:0 1:2:6"));
        yield return Bad("refuse-seq", all.Encode(), "INP08", "events 4 and 5 when the port's floor is 4: seq 4 is a duplicate", "the port state says floor 4", ("in.plan", "ports"), ("in.port-state", "0:4:0 1:2:6"));
        yield return Bad("refuse-ack", all.Encode(), "INP09", "an acknowledgement of 3 when 3 is already acknowledged", "the port state says acked 3", ("in.plan", "ports"), ("in.port-state", "0:3:0 1:3:6"));
        var reroute = TickInput.Empty(9) with { Routes = new[] { new Route(1, Slice.World) } };
        yield return Bad("refuse-pending", reroute.Encode(), "INP15", "departures still has three pending events", "route changes before acknowledgements", ("in.plan", "ports"), ("in.port-state", "1:2:6"));
        var foreign = all with { Events = new[] { all.Events[0] with { Sender = Slice.World } } };
        yield return Bad("refuse-sender", foreign.Encode(), "INP16", "an event from another world", "sender differs from the route", ("in.plan", "ports"), ("in.port-state", "0:3:0 1:2:6"));
        var changed = all with { Routes = new[] { new Route(0, Slice.World) },
            Events = new[] { all.Events[0] with { Sender = Slice.World, Seq = 1 } } };
        yield return new Vector("input", "ports-rebound", changed.Encode(), "changing the source resets its floor before delivery", "accept") {
            Inputs = [("in.plan", "ports"), ("in.port-state", "0:3:0 1:2:6"), ("in.peer", player.ToString())],
            Values = [V("tick", 9), V("switch", "none"), V("records", "routes 1 commands 1 samples 1 events 1 acks 1")],
        };
        yield return Bad("refuse-trailing", [.. r, 0], "INP10", "slice-right with one byte after its acknowledgements", "one zero byte appended");

        var recording = new Recording(Slice.World, new[] { right, TickInput.Empty(2), buttons with { Tick = 3 } });
        yield return new Vector("recording", "slice", recording.Encode(), "three ticks of the slice's seat: full right, nothing, then a stick with a button", "accept") { Values = [V("world", Slice.World), V("ticks", 3), V("commands", 2)] };
        yield return RefusedBytes("recording", "refuse-truncated", recording.Encode()[..^1], "INP01", "a recording cut inside its last tick", "last byte missing");
        yield return RefusedBytes("recording", "refuse-gap", (recording with { Inputs = new[] { right, buttons with { Tick = 3 } } }).Encode(), "INP11", "tick 3 after tick 1", "tick 2 is missing");
        yield return RefusedBytes("recording", "refuse-switch", (recording with { Inputs = new[] { right with { Switch = Plans.Constant.Hash } } }).Encode(), "INP21", "a sealed input where a seat's commands belong", "tick 1 carries a switch");

        var owner = Digest.Of(Convert.FromHexString(Releases.Root));  // the owner's root, named as a node is: the SHA-256 of its public key
        var genesis = new Lease(Slice.World, 0, owner, 1, Digest.Zero, Digest.Zero);
        yield return new Vector("lease", "genesis-body", genesis.Body(), "the signing input of the slice's epoch-0 lease: held by the owner from tick 1; the owner's root signs these bytes (ecdsa-p384-sha384, law input/signatures)", "accept") { Values = [V("epoch", 0), V("from-tick", 1)] };
        var arena = Arena.Genesis(Plans.Slice, Slice.Layout, Slice.World);
        yield return RefusedBytes("lease", "refuse-short", genesis.Body()[..^1], "INP01", "truncated genesis signing input", "last byte missing");
        var signedLease = new SignedVector("lease", "genesis", false, genesis.Body(), bytes => {
            var (lease, signer, signature) = Lease.Decode(bytes);
            Signatures.VerifyRecord(lease.Body(), signature, signer, Convert.FromHexString(Releases.Root));
            return lease.Body();
        }, () => genesis.Signed(owner, Signatures.SignRecord(genesis.Body(), Releases.RootSecret))).Bytes();
        yield return new Vector("lease", "genesis", signedLease, "the genesis lease signed by the owner's root (P-384), named by transfer-body", "accept") {
            Inputs = [("in.record", "signed")], Values = [V("epoch", 0), V("from-tick", 1), V("signer", owner)]
        };
        (Checkpoint Record, byte[] Snapshot)? cut = null;
        Trace.Text((record, snapshot) => cut = (record, snapshot));
        var (checkpoint, snapshot) = cut ?? throw new LawFailure("missing pre-switch checkpoint");
        yield return new Vector("state", "slice-tick300", snapshot, "the trace's arena before the switch, named by checkpoint/slice", "accept") {
            Inputs = at(checkpoint.Tick), Values = [V("state-hash", checkpoint.State)]
        };
        yield return new Vector("checkpoint", "slice", checkpoint.Encode(), "the trace at tick 300, naming state/slice-tick300", "accept") { Values = [V("tick", checkpoint.Tick), V("state", checkpoint.State)] };
        yield return RefusedBytes("checkpoint", "refuse-short", checkpoint.Encode()[..^1], "INP01", "truncated checkpoint", "snapshot hash lacks its last byte");
        var before = NodeLaws.Before(checkpoint);
        yield return RefusedBytes("checkpoint", "refuse-v1", before, "INP01", "a whole checkpoint of the version before, whose state was a SHA-256", "its tag is puck.checkpoint.v1");
        var holderB = Digest.Of(NodeKey.Value);  // the test node: SHA-256 of its P-384 public key
        var next = new Lease(Slice.World, 1, holderB, checkpoint.Tick + 1, Digest.Of(checkpoint.Encode()), Digest.Of(signedLease));
        yield return new Vector("lease", "transfer-body", next.Body(), "the signing input of the epoch-1 lease to the test node from tick 301, naming the checkpoint above; signed by the epoch-0 holder", "accept") { Values = [V("epoch", 1), V("from-tick", 301)] };
        var ready = new Prepare(Slice.World, 0, holderB, Plans.Slice.Hash, Plans.Constant.Hash, Prepare.Ready, "");
        var signedPrepare = new SignedVector("prepare", "ready-signed", false, ready.Body(), bytes => {
            var (prepare, signature) = Prepare.Decode(bytes);
            Signatures.VerifyRecord(prepare.Body(), signature, prepare.Node, NodeKey.Value);
            return prepare.Body();
        }, () => ready.Signed(Signatures.SignRecord(ready.Body(), Releases.NodeSecret))).Bytes();
        var signed = new Vector("prepare", "ready-signed", signedPrepare, "the ready acknowledgement signed by the test node with P-384", "accept") {
            Inputs = [("in.record", "signed")], Values = [V("status", 1), V("reason", "none")]
        };
        yield return signed;
        yield return signed with { Name = "refuse-signature-length", Bytes = signed.Bytes[..^1], Meaning = "truncated prepare record", Expect = "refuse INP01", Defect = "one signature byte short", Values = [] };
        yield return new Vector("prepare", "refuse-scheme", ready.Signed(new TaggedSignature("ed25519", new byte[64])), "a prepare naming a scheme v1 does not use", "refuse INP17") {
            Inputs = [("in.record", "signed")], Defect = "ed25519",
        };
        yield return new Vector("prepare", "ready", ready.Body(), "the test node's ready acknowledgement for slice → slice-constant (signing input)", "accept") { Values = [V("status", 1), V("reason", "none")] };
        var refused = ready with { Status = Prepare.Refused, Reason = "pipeline draw on RADV reports Scratch Memory Size = 1024" };
        yield return new Vector("prepare", "refused", refused.Body(), "a refusal at prepare with its reason (signing input)", "accept") { Values = [V("status", 2), V("reason", refused.Reason)] };
        yield return new Vector("prepare", "refuse-status", (ready with { Status = 3 }).Body(), "status 3, which is neither ready nor refused", "refuse INP13") { Defect = "status 3" };

        var accepted = Acceptance();
        var placeholder = $"{P384Signature.Scheme} {P384Signature.PlaceholderHex}";
        yield return new Vector("report", "accepted", AcceptedReport.Value, "the test node's signed report accepting slice-constant at tick 301", "accept", Text: true) { Values = [V("outcome", "accepted 301")] };
        var refusedReport = accepted with { Accepted = false, Tick = 4120, Reason = "the pool at 64 would shrink to 4 but slot 5 is live" };
        var invalid = Encoding.ASCII.GetBytes(refusedReport.SigningInput() + $"signature {placeholder}\n");
        invalid[invalid.AsSpan().IndexOf("the pool"u8)] = 0xff;
        yield return RefusedBytes("report", "refuse-nonascii", invalid, "INP12", "a byte outside the report alphabet", "0xff in the reason");
        yield return new Vector("report", "refused", SignedReport("refused", refusedReport), "a switch refused at tick 4120 with the migration's reason", "accept", Text: true) { Values = [V("outcome", "refused 4120")] };
        yield return new Vector("report", "refuse-scheme", Encoding.ASCII.GetBytes(accepted.SigningInput() + $"signature ed25519 {new string('0', 128)}\n"), "a report signed with a scheme v1 does not use", "refuse INP17", Text: true) { Defect = "ed25519" };
        yield return new Vector("report", "refuse-order", Encoding.ASCII.GetBytes(accepted.SigningInput().Replace("epoch 0\n", "") + $"epoch 0\nsignature {placeholder}\n"), "the epoch line moved after outcome", "refuse INP12", Text: true) { Defect = "line order" };

        var after1 = (byte[])arena.Clone();
        long[] pos = [0, 0], vel = [0, 0];
        Slice.Tick(pos, vel, 32767, 0);
        new byte[] { 0xFF, 0x7F, 0, 0, 0, 0 }.CopyTo(after1, 0);
        BinaryPrimitives.WriteInt64LittleEndian(after1.AsSpan(64), pos[0]);
        BinaryPrimitives.WriteInt64LittleEndian(after1.AsSpan(80), vel[0]);
        (string, string)[] at(ulong t) => [("in.plan", "slice"), ("in.world", Slice.World.ToString()), ("in.tick", t.ToString())];
        yield return new Vector("state", "slice-genesis", arena, "the slice's arena at genesis (4096 zero bytes: no streams) and its state hash at tick 0", "accept") {
            Inputs = at(0), Values = [V("state-hash", StateHash.Compute(Slice.World, 0, Plans.Slice.SimPlan, arena))] };
        yield return new Vector("state", "slice-tick1", after1, "the arena after tick 1 of the trace (full right): pos.x = vel.x = 262, the seat's command in the world block", "accept") {
            Inputs = at(1), Values = [V("state-hash", StateHash.Compute(Slice.World, 1, Plans.Slice.SimPlan, after1))] };
        yield return new Vector("state", "refuse-padding", Set(after1, b => b[7] = 1), "a byte between the world block (6 bytes) and shape (at 64) set", "refuse LAY10") { Inputs = at(1), Defect = "byte 7 is 1" };
    }
}

public static class ChainLaws {
    [Law("chain/slice-trace")]
    public static void SliceTrace() {
        Assert.True(File.Exists(Trace.Path), "chain/slice-trace.txt is missing; run the laws with --write-vectors");
        var want = Trace.Text();
        var got = File.ReadAllText(Trace.Path).ReplaceLineEndings("\n");
        if (want != got) {
            var a = want.Split('\n');
            var b = got.Split('\n');
            var i = 0;
            while (i < a.Length && i < b.Length && a[i] == b[i]) {
                i++;
            }
            throw new LawFailure($"chain/slice-trace.txt line {i + 1} differs from the recomputed trace (rerun --write-vectors if the change is intended)");
        }
        var lines = got.Split('\n').Where(l => l.StartsWith("tick ", StringComparison.Ordinal)).ToList();
        Assert.Equal(Trace.Ticks, lines.Count, "ticks in the trace");
        foreach (var line in lines) {
            var f = line.Split(' ');
            Assert.Bytes(Trace.Input(int.Parse(f[1])).Encode(), Convert.FromHexString(f[7]), $"tick {f[1]}'s input");
        }
    }

    /// <summary>The attack on C 1: the same inputs under two plans give different chains, so no reader can confuse them.</summary>
    [Law("chain/plan-in-chain")]
    public static void PlanInChain() {
        var input = Trace.Input(1).Encode();
        var a = Chain.Next(Chain.Genesis(Slice.World, Plans.Slice.Hash), Slice.World, 0, 1, Plans.Slice.Hash, input);
        var b = Chain.Next(Chain.Genesis(Slice.World, Plans.Slice.Hash), Slice.World, 0, 1, Plans.Constant.Hash, input);
        Assert.True(a != b, "one tick's input under two plans must chain differently");
        var e1 = Chain.Next(Chain.Genesis(Slice.World, Plans.Slice.Hash), Slice.World, 1, 1, Plans.Slice.Hash, input);
        Assert.True(a != e1, "the epoch is in the chain");
        var arena = Arena.Genesis(Plans.Slice, Slice.Layout, Slice.World);
        Assert.Equal(StateHash.Compute(Slice.World, 5, Plans.Slice.SimPlan, arena), StateHash.Compute(Slice.World, 5, Plans.Color.SimPlan, arena), "the state hash does not see a colour edit");
    }
}
