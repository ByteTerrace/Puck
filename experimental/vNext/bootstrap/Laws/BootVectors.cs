using Puck.Formats;

namespace Puck.Laws;

public static partial class VectorFiles {
    static IEnumerable<(string, string)> ReadBoot(byte[] bytes) {
        var b = Boot.Decode(bytes);
        Assert.Bytes(bytes, b.Encode(), "boot record re-encoded");
        yield return V("reason", b.Reason.ToString().ToLowerInvariant());
        yield return V("run-ordinal", b.RunOrdinal);
        yield return V("manifest", $"{b.Sequence} {b.Manifest}");
        yield return V("node-plan", b.NodePlan);
        yield return V("worlds", string.Join(' ', b.Worlds.Select(w => $"{w.Family}:{w.World.ToString()[..8]}:{w.Plan.ToString()[..8]}:{(w.Recording.IsZero ? "live" : w.Recording.ToString()[..8])}")));
        if (b.Worlds.Any(w => w.Switches.Count > 0)) {
            yield return V("switches", string.Join(' ', b.Worlds.Select(w => $"{w.Family}:{string.Join(',', w.Switches.Select(s => $"{s.Tick}@{s.Plan.ToString()[..8]}"))}")));
        }
        if (b.Record) {
            yield return V("record", "1");
        }
        if (b.Worlds.Any(w => !w.Checkpoint.IsZero)) {
            yield return V("checkpoints", string.Join(' ', b.Worlds.Select(w => $"{w.Family}:{(w.Checkpoint.IsZero ? "genesis" : w.Checkpoint.ToString()[..8])}")));
        }
    }

    static partial void RegisterBoot() {
        Reader("boot", ReadBoot);
        Source(BootVectors);
    }

    static IEnumerable<Vector> BootVectors() {
        const string D = "boot";
        var slice = new BootWorld("slice", Plans.Slice.Hash, Puck.Laws.Slice.World, Digest.Zero);
        var first = new Boot(BootReason.Fresh, 0, 1, Puck.Laws.Slice.StandIn("manifest 1"), Plans.Node(PlanOs.Windows).Hash, new[] { slice });
        var bytes = first.Encode();
        yield return Accepted(D, "slice", bytes, "a fresh node told to run the slice with its seat on a device", ReadBoot);
        yield return Accepted(D, "recorded", (first with { Reason = BootReason.Restart, Sequence = 2, Worlds = new[] { slice with { Recording = Puck.Laws.Slice.StandIn("recording") } } }).Encode(),
            "a restarted node told to play a recording in the slice's seat", ReadBoot);
        var other = new BootWorld("slice", Plans.Slice.Hash, WorldId.Make(Puck.Laws.Slice.StandIn("owner"), "slice", new byte[16]), Digest.Zero);
        var pair = new[] { slice, other }.OrderBy(w => w.World).Append(new BootWorld("zone", Plans.Ports.Hash, WorldId.Make(Puck.Laws.Slice.StandIn("owner"), "zone", new byte[16]), Digest.Zero)).ToArray();
        yield return Accepted(D, "three-worlds", (first with { Reason = BootReason.Switch, RunOrdinal = 3, Worlds = pair }).Encode(),
            "a node swapped in, whose run is export 3: two worlds of one family, then a zone", ReadBoot);
        var scheduled = first with { Reason = BootReason.Restart, Worlds = new[] { slice with { Recording = Puck.Laws.Slice.StandIn("recording"),
            Switches = new[] { new BootSwitch(301, Plans.Constant.Hash), new BootSwitch(450, Plans.Slice.Hash) } } } };
        yield return Accepted(D, "scheduled", scheduled.Encode(), "a replay with two hot updates: the slice's recording, the constant edit at 301 and back at 450", ReadBoot);
        var scheduledBytes = scheduled.Encode();
        yield return Refused(D, "refuse-switch-order", scheduledBytes, b => PutU32(b, 96 + 168 + 40, 300), "ABI06", "switches out of order", "the second switch's tick is 300, before 301");
        yield return Refused(D, "refuse-switch-zero", scheduledBytes, b => { PutU32(b, 96 + 168, 0); PutU32(b, 96 + 168 + 4, 0); }, "ABI06", "a switch at tick 0", "the first switch's tick is 0");
        yield return Refused(D, "refuse-switch-size", scheduledBytes, b => PutU32(b, 96 + 164, 3), "ABI06", "a switch count the record does not hold", "the world's switch count is 3");
        var checkpoint = Digest.Of(Hex.ReadVector(File.ReadAllText(Path.Combine(Paths.Vectors, "checkpoint", "slice.hex"))));
        var resumed = first with { Reason = BootReason.Restart, Worlds = new[] { slice with { Checkpoint = checkpoint } } };
        yield return Accepted(D, "resumed", resumed.Encode(), "a restarted node told to resume the slice after tick 300 from checkpoint/slice", ReadBoot);
        yield return Accepted(D, "resumed-older", (resumed with { Worlds = new[] { slice with { Checkpoint = checkpoint, Older = Puck.Laws.Slice.StandIn("older checkpoint") } } }).Encode(),
            "the same with the checkpoint it continued, which the node resumes after when the first is damaged or refused", ReadBoot);
        yield return RefusedBytes(D, "refuse-older-alone", (first with { Worlds = new[] { slice with { Older = checkpoint } } }).Encode(), "ABI06", "an older checkpoint with no newer one", "the world's first checkpoint is zero");
        var cut = resumed.Encode()[..^64];
        PutU32(cut, 4, (uint)cut.Length);
        yield return RefusedBytes(D, "refuse-checkpoint-missing", cut, "ABI06", "the resumed slice's boot record without its checkpoints, its size agreeing", "the size is 264: no checkpoint follows the world");
        yield return Accepted(D, "recording", (first with { Record = true }).Encode(), "the slice's node told to keep what its seat does", ReadBoot);
        yield return Refused(D, "refuse-flags", bytes, b => PutU32(b, 92, 2), "ABI06", "a flag that is not defined", "the flags are 2");
        yield return Accepted(D, "no-worlds", (first with { Worlds = Seq<BootWorld>.Empty }).Encode(), "a node with no world to run", ReadBoot);
        yield return Refused(D, "refuse-version", bytes, b => PutU32(b, 0, 1), "ABI06", "a boot record of version 1", "the version is 1");
        yield return Refused(D, "refuse-size", bytes, b => PutU32(b, 4, 264), "ABI06", "a size that its one world does not fill", "the size is 264");
        yield return Refused(D, "refuse-reason", bytes, b => PutU32(b, 8, 4), "ABI06", "a reason outside 1 to 3", "the reason is 4");
        yield return RefusedBytes(D, "refuse-truncated", bytes[..200], "ABI06", "the slice's boot record cut inside its world", "only the first 200 bytes");
        yield return Refused(D, "refuse-family", bytes, b => PutU32(b, 96 + 96, 65), "ABI06", "a family of 65 bytes", "the family's length is 65");
        yield return Refused(D, "refuse-padding", bytes, b => b[96 + 100 + 10] = 1, "ABI06", "a byte after the family's name", "byte 206 is 01");
        yield return RefusedBytes(D, "refuse-order", (first with { Worlds = pair.Reverse().ToArray() }).Encode(), "ABI06", "worlds out of order", "the zone comes first");
        yield return RefusedBytes(D, "refuse-twice", (first with { Worlds = new[] { slice, slice } }).Encode(), "ABI06", "one world listed twice", "the slice is listed twice");
    }
}
