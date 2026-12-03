using Puck.Networking;

namespace Puck.World.Protocol;

public static partial class WorldWireCodec {
    /// <summary>Writes a captured interval with its optional music coordinates, the leaf shared by barriers and records.</summary>
    public static void WriteInputInterval(WireWriter writer, WorldInputInterval interval) {
        writer.WriteUInt64(value: interval.Tick); writer.WriteUInt64(value: interval.EngineStart); writer.WriteUInt64(value: interval.EngineDuration);
        writer.WriteOptional(value: interval.Music, writeValue: static (w, music) => { w.WriteUInt64(value: music.ElapsedTicks); w.WriteInt64(value: music.TicksPerBeat); w.WriteInt32(value: music.BeatsPerBar); });
    }
    /// <summary>Reads a captured interval written by <see cref="WriteInputInterval"/>.</summary>
    public static WorldInputInterval ReadInputInterval(ref WireReader reader) => new(reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadUInt64(),
        reader.ReadOptional(readValue: static (ref WireReader r) => new WorldInputMusicClock(r.ReadUInt64(), r.ReadInt64(), r.ReadInt32())));
    /// <summary>The fewest bytes <see cref="WriteInputInterval"/> writes: three tick counts and an absent music clock.</summary>
    public const int InputIntervalMinimumBytes = ((3 * sizeof(ulong)) + 1);
    /// <summary>Returns the bytes <see cref="WriteInputInterval"/> writes for an interval.</summary>
    /// <param name="interval">The interval.</param>
    /// <returns>The byte count.</returns>
    public static int InputIntervalSize(WorldInputInterval interval) =>
        (InputIntervalMinimumBytes + (interval.Music.HasValue ? (sizeof(ulong) + sizeof(long) + sizeof(int)) : 0));
    // One continuation decision: channel, previous and current raw values, reason, hold press and held-since.
    private const int InputContinuationBytes = (sizeof(ushort) + sizeof(long) + sizeof(long) + 1 + sizeof(ulong) + sizeof(long));
    /// <summary>The fewest bytes <see cref="WriteInputSwitch"/> writes: an interval, the epoch and mappings, and empty
    /// activation and decision tables.</summary>
    public const int InputSwitchMinimumBytes = (InputIntervalMinimumBytes + sizeof(ulong) + sizeof(ushort) + sizeof(ushort) + sizeof(int) + 1 + sizeof(ushort));
    /// <summary>Returns the bytes <see cref="WriteInputSwitch"/> writes for a barrier.</summary>
    /// <param name="value">The barrier.</param>
    /// <returns>The byte count.</returns>
    public static int InputSwitchSize(WorldInputSwitch value) =>
        ((InputSwitchMinimumBytes - InputIntervalMinimumBytes) + InputIntervalSize(interval: value.Interval) +
            (value.ConsumedActivations.Length * sizeof(ulong)) + (value.Decisions.Length * InputContinuationBytes));
    /// <summary>Writes the complete barrier leaf shared by publications and checkpoints.</summary>
    public static void WriteInputSwitch(WireWriter writer, WorldInputSwitch value) {
        WriteInputInterval(writer, value.Interval);
        writer.WriteUInt64(value: value.Epoch); writer.WriteUInt16(value: value.From); writer.WriteUInt16(value: value.To);
        if (value.ConsumedActivations.Length > WorldInputSwitch.MaximumConsumedActivations) { throw new ArgumentException(message: "input boundary exceeds its activation budget", paramName: nameof(value)); }
        writer.WriteInt32(value: value.ConsumedActivations.Length);
        foreach (var activation in value.ConsumedActivations.Span) { writer.WriteUInt64(value: activation); }
        writer.WriteBoolean(value: value.Reset);
        if (value.Decisions.Length > ChannelLimits.MaxChannels) { throw new ArgumentException(message: "input boundary exceeds the live action budget", paramName: nameof(value)); }
        writer.WriteUInt16(value: ((ushort)value.Decisions.Length));
        foreach (var decision in value.Decisions.Span) {
            writer.WriteUInt16(value: decision.Channel); writer.WriteInt64(value: decision.PreviousRaw); writer.WriteInt64(value: decision.CurrentRaw);
            writer.WriteByte(value: ((byte)decision.Reason)); writer.WriteUInt64(value: decision.HoldPress); writer.WriteFixed(value: decision.HeldSince);
        }
    }
    /// <summary>Reads a bounded barrier, preserving each action's reason and original hold.</summary>
    public static WorldInputSwitch ReadInputSwitch(ref WireReader reader) {
        var interval = ReadInputInterval(ref reader);
        var epoch = reader.ReadUInt64(); var from = reader.ReadUInt16(); var to = reader.ReadUInt16();
        var activations = reader.ReadArray("input transition activations", static (ref WireReader r) => r.ReadUInt64(), WorldInputSwitch.MaximumConsumedActivations);
        var reset = reader.ReadBoolean();
        var count = reader.ReadUInt16();

        if ((count > ChannelLimits.MaxChannels) || ((count * ((long)InputContinuationBytes)) > reader.Remaining)) {
            reader.Fail(detail: "input boundary exceeds live actions or remaining payload", refusal: WireRefusal.CountOutOfRange);
            return default;
        }
        var decisions = ((count == 0) ? [] : new WorldInputContinuation[count]);

        for (var index = 0; ((index < decisions.Length) && !reader.Failed); index++) {
            var channel = reader.ReadUInt16(); var previous = reader.ReadInt64(); var current = reader.ReadInt64(); var reason = reader.ReadByte();
            var press = reader.ReadUInt64(); var since = reader.ReadFixed();

            if ((channel >= WorldInputCatalog.MaximumLogicalChannels) || (reason > ((byte)WorldInputContinuationReason.Reset))) {
                reader.Fail(detail: "input boundary channel or reason is invalid", refusal: WireRefusal.PayloadMalformed);
                break;
            }
            decisions[index] = new(Channel: channel, CurrentRaw: current, HeldSince: since, HoldPress: press, PreviousRaw: previous, Reason: ((WorldInputContinuationReason)reason));
        }
        return new(ConsumedActivations: activations, Decisions: decisions, Epoch: epoch, From: from, Interval: interval, Reset: reset, To: to);
    }
}
