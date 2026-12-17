using System.Numerics;
using System.Text;
using Puck.Maths;
using Puck.Networking;
using Puck.Physics.Motion;
using Puck.World.Protocol;

[assembly: WireShape(typeof(WorldPoseCarry))]

namespace Puck.World.Server;

// The simulation already published these coordinates as floats. Difference their IEEE words, one mask bit per
// lane, so a change along a single axis costs just that axis and even a zero changing sign survives the wire.
// Register values are the authority's original fixed-point bits. A sample never holds a one-shot event.
[WireRecord(Deltas = true, Check = nameof(CheckSample))]
internal readonly partial record struct WorldBodySample(
    [WireSent] int Index,
    [WireSent(SharesMask = true)] int Generation,
    [WireSent(Delta = WireDeltaForm.Difference)] int X,
    [WireSent(Delta = WireDeltaForm.Difference)] int Y,
    [WireSent(Delta = WireDeltaForm.Difference)] int Z,
    [WireSent(Delta = WireDeltaForm.Difference)] int Qx,
    [WireSent(Delta = WireDeltaForm.Difference)] int Qy,
    [WireSent(Delta = WireDeltaForm.Difference)] int Qz,
    [WireSent(Delta = WireDeltaForm.Difference)] int Qw,
    [WireSent(Delta = WireDeltaForm.Difference)] int Heading,
    [WireSent] int R,
    [WireSent(SharesMask = true)] int G,
    [WireSent(SharesMask = true)] int B,
    [WireSent] bool Active,
    [WireSent] byte Kit,
    [WireSent(SharesMask = true)] ushort Look,
    [WireSent(SharesMask = true)] int Placement,
    [WireSent] BodyFacts Facts,
    [WireSent(Cap = StateCapacity.MaxBodySlots)] ReadOnlyMemory<long> State,
    [WireSent] int Mount,
    [WireSent(Cap = WorldLookAttachments.MaxChoices)] ReadOnlyMemory<short> Wears
) {
    private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
    private static float Float(int value) => BitConverter.Int32BitsToSingle(value);

    public static WorldBodySample Capture(in EntitySnapshot entry, int placement, bool retain) => new(
        entry.Index, entry.Generation, Bits(entry.Position.X), Bits(entry.Position.Y), Bits(entry.Position.Z),
        Bits(entry.Orientation.X), Bits(entry.Orientation.Y), Bits(entry.Orientation.Z), Bits(entry.Orientation.W),
        Bits(entry.Heading), Bits(entry.BodyColor.X), Bits(entry.BodyColor.Y), Bits(entry.BodyColor.Z),
        entry.Active, entry.Kit, entry.Look, placement, entry.Facts,
        retain && !entry.State.IsEmpty ? entry.State.ToArray() : entry.State, entry.Mount,
        retain && !entry.Wears.IsEmpty ? entry.Wears.ToArray() : entry.Wears);

    public EntitySnapshot Deliver(string[] names, EntityContinuity continuity) => new(
        Index, new Vector3(Float(X), Float(Y), Float(Z)), new Quaternion(Float(Qx), Float(Qy), Float(Qz), Float(Qw)),
        new Vector3(Float(R), Float(G), Float(B)), Active, Kit, Look, continuity, Generation,
        Placement == 0 ? null : names[Placement - 1], Float(Heading), Facts, State, Mount, Wears);

    private static void CheckSample(ref WireReader reader, in WorldBodySample sample) {
        if ((uint)sample.Index >= WorldBodiesLimits.IndexLimit || sample.Mount is < -1 or >= WorldBodiesLimits.IndexLimit ||
            sample.Mount == sample.Index || (uint)sample.Placement > WorldBodiesLimits.IndexLimit) {
            reader.Fail(WireRefusal.PayloadMalformed, "invalid body slot, mount or placement number");
        }
        if (!float.IsFinite(Float(sample.X)) || !float.IsFinite(Float(sample.Y)) || !float.IsFinite(Float(sample.Z)) ||
            !float.IsFinite(Float(sample.Qx)) || !float.IsFinite(Float(sample.Qy)) || !float.IsFinite(Float(sample.Qz)) ||
            !float.IsFinite(Float(sample.Qw)) || !float.IsFinite(Float(sample.Heading)) ||
            !float.IsFinite(Float(sample.R)) || !float.IsFinite(Float(sample.G)) || !float.IsFinite(Float(sample.B))) {
            reader.Fail(WireRefusal.PayloadMalformed, "non-finite body pose or color");
        }
        foreach (var choice in sample.Wears.Span) {
            if (choice < -1) { reader.Fail(WireRefusal.PayloadMalformed, "invalid body attachment case"); break; }
        }
    }
}

[WireRecord(Check = nameof(CheckEvent))]
internal readonly partial record struct WorldBodyEvent(
    [WireSent] int Index,
    [WireSent] EntityContinuityKind Kind,
    [WireSent] float Seconds,
    [WireSent] WorldPoseCarry? Carried
) {
    private static void CheckEvent(ref WireReader reader, in WorldBodyEvent item) {
        if ((item.Kind == EntityContinuityKind.Carry && item.Carried is null) || !float.IsFinite(item.Seconds) ||
            (item.Carried is { Scale: var scale } && (!float.IsFinite(scale) || scale <= 0f))) {
            reader.Fail(WireRefusal.PayloadMalformed, "invalid body continuity or carried motion");
        }
    }
}

[WireRecord]
internal readonly partial record struct WorldBodyEvents([WireSent(Cap = WorldBodiesLimits.IndexLimit)] WorldBodyEvent[] Items);

[WireRecord]
internal readonly partial record struct WorldBodyNames(
    [WireSent(Cap = WorldBodiesLimits.IndexLimit, StringCap = WireLimits.MaxStringBytes)] string[] Items);

// A generation holds just its last queued sample table. Each table owns only its own immutable data, including
// names numbered from the first visible use. Retaining one table cannot keep a chain or a departed body alive.
internal sealed class WorldBodySamples(WorldBodySample[] rows, WorldBodyNames names) {
    public WorldBodySample[] Rows { get; } = rows;
    private WorldBodyNames Names { get; } = names;

    public static WorldBodySamples Capture(ReadOnlySpan<EntitySnapshot> source, out WorldBodyEvents events, bool retain) {
        var samples = new WorldBodySample[source.Length];
        Dictionary<string, int>? numbers = null;
        List<WorldBodyEvent>? pending = null;
        for (var i = 0; i < source.Length; i++) {
            ref readonly var entry = ref source[i];
            var placement = 0;
            if (entry.PlacementId is { } name) {
                numbers ??= new(StringComparer.Ordinal);
                if (!numbers.TryGetValue(name, out placement)) {
                    placement = numbers.Count + 1;
                    numbers.Add(name, placement);
                }
            }
            samples[i] = WorldBodySample.Capture(entry, placement, retain);
            var hint = entry.Continuity;
            if (hint != default || BitConverter.SingleToInt32Bits(hint.Seconds) != 0) {
                (pending ??= []).Add(new(entry.Index, hint.Kind, hint.Seconds, hint.Carried));
            }
        }
        events = new(pending?.ToArray() ?? []);
        var table = numbers is null ? [] : new string[numbers.Count];
        if (numbers is not null) {
            foreach (var (name, number) in numbers) { table[number - 1] = name; }
        }
        return new(samples, new(table));
    }

    // Covers every reconstructed slot, including those the change list omitted. The scratch buffer holds one
    // encoded record at a time. The digest of the table is independent of the baseline and of the sparse layout.
    public ulong Digest(in WorldBodyEvents events) {
        var scratch = new WireWriter();
        var hash = ProbeHash.Create();
        hash.Add(WorldBodyNames.Digest(scratch, Names));
        foreach (ref readonly var sample in Rows.AsSpan()) { hash.Add(WorldBodySample.Digest(scratch, sample)); }
        hash.Add(WorldBodyEvents.Digest(scratch, events));
        return hash.Value;
    }

    public void AppendText(StringBuilder text, in WorldBodyEvents events) {
        if (Names.Items.Length != 0) {
            text.Append(" | placements ");
            WorldBodyNames.AppendText(text, Names);
        }
        foreach (ref readonly var sample in Rows.AsSpan()) {
            text.Append(" | body ");
            WorldBodySample.AppendText(text, sample);
        }
        if (events.Items.Length != 0) {
            text.Append(" | continuity ");
            WorldBodyEvents.AppendText(text, events);
        }
    }

    public int Write(WireWriter writer, WorldBodySamples? baseline, in WorldBodyEvents events) {
        var changed = 0;
        if (baseline is null) {
            WorldBodyNames.Write(writer, Names);
            foreach (ref readonly var sample in Rows.AsSpan()) { WorldBodySample.Write(writer, sample); }
            changed = Rows.Length;
        } else {
            var renamed = !WorldBodyNames.WireEquals(baseline.Names, Names);
            writer.WriteBoolean(renamed);
            if (renamed) { WorldBodyNames.Write(writer, Names); }

            // Merge in slot order. Positive gaps name changed slots (odd for removals), zero ends the list.
            // A join or departure leaves all the following slots on their own baselines.
            var old = baseline.Rows;
            int prior = -1, i = 0, j = 0;
            while (i < old.Length || j < Rows.Length) {
                if (i < old.Length && (j == Rows.Length || old[i].Index < Rows[j].Index)) {
                    writer.WriteVarCount(((old[i].Index - prior) << 1) | 1);
                    prior = old[i++].Index;
                    continue;
                }
                ref readonly var sample = ref Rows[j++];
                var matches = i < old.Length && old[i].Index == sample.Index;
                if (matches && WorldBodySample.WireEquals(old[i], sample)) { i++; continue; }
                writer.WriteVarCount((sample.Index - prior) << 1);
                prior = sample.Index;
                if (matches) { WorldBodySample.WriteDelta(writer, old[i++], sample); }
                else { WorldBodySample.Write(writer, sample); }
                changed++;
            }
            writer.WriteVarCount(0);
        }
        WorldBodyEvents.Write(writer, events);
        writer.WriteUInt64(Digest(events));
        return changed;
    }

    public static WorldBodySamples? Read(ref WireReader reader, int count, WorldBodySamples? baseline, out EntitySnapshot[] entries) {
        entries = [];
        var names = baseline is null || reader.ReadBoolean() ? WorldBodyNames.Read(ref reader) : baseline.Names;
        if (reader.Failed) { return null; }
        if (names.Items.Length > count || count - (baseline?.Rows.Length ?? 0) > reader.Remaining / WorldBodySample.Size(default)) {
            reader.Fail(WireRefusal.PayloadMalformed, "body table does not fit its snapshot");
            return null;
        }
        var samples = new WorldBodySample[count];
        if (baseline is null) {
            for (var i = 0; i < count && !reader.Failed; i++) { samples[i] = WorldBodySample.Read(ref reader); }
        } else if (!Apply(ref reader, baseline.Rows, samples)) {
            reader.Fail(WireRefusal.PayloadMalformed, "invalid body change list");
            return null;
        }
        var events = WorldBodyEvents.Read(ref reader);
        var digest = reader.ReadUInt64();
        if (reader.Failed) { return null; }
        var result = new WorldBodySamples(samples, names);
        if (result.Digest(events) != digest) {
            reader.Fail(WireRefusal.PayloadMalformed, "body sample digest mismatch");
            return null;
        }

        entries = new EntitySnapshot[count];
        int last = -1, next = 0;
        for (var i = 0; i < count; i++) {
            ref readonly var sample = ref samples[i];
            if (sample.Index <= last || sample.Placement > names.Items.Length) {
                reader.Fail(WireRefusal.PayloadMalformed, "unsorted body sample or unknown placement");
                return null;
            }
            var hint = default(EntityContinuity);
            if (next < events.Items.Length && events.Items[next].Index == sample.Index) {
                ref readonly var item = ref events.Items[next++];
                hint = new(item.Kind, item.Seconds, item.Carried);
            }
            entries[i] = sample.Deliver(names.Items, hint);
            last = sample.Index;
        }
        if (next != events.Items.Length) {
            reader.Fail(WireRefusal.PayloadMalformed, "unmatched body continuity event");
            return null;
        }
        return result;
    }

    private static bool Apply(ref WireReader reader, WorldBodySample[] old, WorldBodySample[] samples) {
        int prior = -1, i = 0, j = 0;
        while (!reader.Failed) {
            var code = reader.ReadVarCount("body change", (WorldBodiesLimits.IndexLimit << 1) | 1);
            if (code == 0) {
                if (old.Length - i != samples.Length - j) { return false; }
                old.AsSpan(i).CopyTo(samples.AsSpan(j));
                return !reader.Failed;
            }
            var slot = prior + (code >> 1);
            if (slot <= prior || slot >= WorldBodiesLimits.IndexLimit) { return false; }
            prior = slot;
            while (i < old.Length && old[i].Index < slot) {
                if (j >= samples.Length) { return false; }
                samples[j++] = old[i++];
            }
            var matches = i < old.Length && old[i].Index == slot;
            if ((code & 1) != 0) {
                if (!matches) { return false; }
                i++;
            } else {
                if (j >= samples.Length) { return false; }
                samples[j] = matches ? WorldBodySample.ReadDelta(ref reader, old[i++]) : WorldBodySample.Read(ref reader);
                if (samples[j++].Index != slot) { return false; }
            }
        }
        return false;
    }
}

/// <summary>Rebuilds the sampled body table and private continuations on one ordered projection stream.</summary>
public sealed class WorldProjectionSamples {
    private readonly WorldOwnBodyReceiver m_ownBodies = new();
    private WorldBodySamples? m_held;
    private WorldStreamStamp m_last;

    /// <summary>Accepts one snapshot after ingress has admitted its stamp. A failed record ends the generation.</summary>
    public bool TryReceive(WorldStreamStamp stamp, bool delta, ReadOnlySpan<byte> payload, out WorldSnapshot snapshot, out WireFailure failure) {
        snapshot = default;
        if (delta && (m_held is null || stamp.Stream != m_last.Stream || stamp.Generation != m_last.Generation ||
            stamp.Ordinal <= m_last.Ordinal)) {
            failure = new(WireRefusal.PayloadMalformed, "body delta without a prior image in this stream generation");
            return false;
        }
        if (!WorldFederationCodec.TryDecodeSnapshot(payload, delta ? m_held : null, out var next, out var decoded, out failure)) { return false; }
        if (!m_ownBodies.TryReceive(stamp, decoded.OwnBodies, out var ownBodies, out var reason)) {
            failure = new(WireRefusal.PayloadMalformed, reason);
            return false;
        }
        snapshot = decoded with { OwnBodies = ownBodies };
        m_held = next;
        m_last = stamp;
        return true;
    }
}
