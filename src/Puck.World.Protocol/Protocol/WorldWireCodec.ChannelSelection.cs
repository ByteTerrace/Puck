using Puck.Networking;

namespace Puck.World.Protocol;

public static partial class WorldWireCodec {
    /// <summary>Writes an authored logical selection. Physical slot masks never cross a grant persistence boundary.</summary>
    public static void WriteChannelSelection(WireWriter writer, WorldChannelSelection selection) {
        writer.WriteArray(items: selection.Channels, writeItem: static (w, name) => w.WriteString(value: name));
        writer.WriteUInt64(value: selection.Registers);
    }
    /// <summary>Reads a bounded logical selection shared by submissions, replays and authority checkpoints.</summary>
    public static WorldChannelSelection ReadChannelSelection(ref WireReader reader) {
        var names = reader.ReadArray("channel selection", static (ref WireReader r) => r.ReadRequiredString("channel name"), WorldInputCatalog.MaximumLogicalChannels);
        var registers = reader.ReadUInt64();

        return new(channels: names, registers: registers);
    }
    /// <summary>Returns the bytes <see cref="WriteChannelSelection"/> writes for a selection.</summary>
    /// <param name="selection">The selection.</param>
    /// <returns>The byte count.</returns>
    public static int ChannelSelectionSize(WorldChannelSelection selection) {
        var bytes = ChannelSelectionMinimumBytes;

        foreach (var name in selection.Channels) { bytes += WireRecordSupport.StringSize(value: name); }
        return bytes;
    }
    /// <summary>The bytes <see cref="WriteChannelSelection"/> writes for a selection that names no channel: the count
    /// and the register bank.</summary>
    public const int ChannelSelectionMinimumBytes = (sizeof(int) + sizeof(ulong));
}
