using System.Buffers.Binary;
using System.Collections.Concurrent;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Lengths and counts the stub is given, each made wrong: it refuses, and reads and writes nothing outside what it was given.</summary>
public static partial class StubLaws {
    /// <summary>A channel name longer than a channel's 32 bytes is refused (REL05), by the first install, before it goes into a request.</summary>
    [Law("stub/channel-bounds", Slow = true)]
    public static void ChannelBounds() {
        var store = Path.Combine(Fresh("channel-bounds"), "store");
        foreach (var name in new[] { new string('a', 33), new string('a', 900), "", "Test", "a/../b" }) {
            Says(Run("first", store, "127.0.0.1:1", name, new string('0', 64)), 1, "refused REL05\n", $"the first install of a channel of {name.Length} bytes");
        }
    }
}
