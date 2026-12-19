namespace Puck.Laws;

/// <summary>src/os/win used as a person uses it: real mouse, keys and text, a pad plugged in and out, and the window dragged.</summary>
public static class WinDeskLaws {
    // Kinds and codes of spec/input.md §7, without the pointer's moves and the window's sizes.
    static string Seen(WinDesk desk, int from = 0) => string.Join(" ", desk.Events.Skip(from).Where(e => e is not { Kind: 5, Code: 0 } and not { Kind: 7 }));
    static string Last(WinDesk desk) => string.Join(" | ", desk.Log.TakeLast(8));

    [Law("os-win/pad", Slow = true)]
    public static void Pad() {
        using var desk = WinDesk.Watch();
        for (var round = 0; round < 2; round++) {
            var from = desk.Events.Length;
            uint device;
            using (var pad = new WinDesk.Pad()) {
                pad.Set(0x1001, left: 255, lx: 32767, ly: 32767);
                Assert.True(desk.Wait(() => desk.Events.Skip(from).Any(e => e is { Kind: 2, Code: 0x130 }), 5000), $"a pad plugged in is heard from; the log: {Last(desk)}");
                device = desk.Events[^1].Device;
                Assert.Equal($"1:0@{device}=32767 1:1@{device}=-32767 1:2@{device}=32767 2:544@{device}=1 2:304@{device}=1", Seen(desk, from), "the held pad");
                from = desk.Events.Length;
                pad.Set(0x8000, right: 255, rx: -32768, ry: -32768);
                Assert.True(desk.Wait(() => desk.Events.Skip(from).Any(e => e is { Kind: 2, Code: 0x134 }), 1000), "the pad changes");
                Assert.Equal($"1:0@{device}=0 1:1@{device}=0 1:3@{device}=-32767 1:4@{device}=32767 1:2@{device}=0 1:5@{device}=32767 2:544@{device}=0 2:304@{device}=0 2:308@{device}=1",
                    Seen(desk, from), "the pad's next state");
                from = desk.Events.Length;
            }
            Assert.True(desk.Wait(() => desk.Events.Skip(from).Any(e => e is { Kind: 2, Code: 0x134, Value: 0 }), 5000), "unplugging is noticed");
            Assert.Equal($"1:3@{device}=0 1:4@{device}=0 1:5@{device}=0 2:308@{device}=0", Seen(desk, from), "an unplugged pad lets go of what it held");
        }
        desk.Close();
    }

    [Law("os-win/keys", Slow = true)]
    public static void Keys() {
        using var desk = WinDesk.Watch();
        desk.Activate();
        var from = desk.Events.Length;
        desk.Key('W', true);
        desk.Key('W', false);
        desk.Type("é🙂");
        WinDesk.Mouse(0x800, data: unchecked((uint)-120));
        Assert.True(desk.Wait(() => desk.Events.Skip(from).Any(e => e is { Kind: 5, Code: 1 }), 2000), $"the wheel arrives; the log: {Last(desk)}");
        // VK_PACKET (231) is how SendInput carries the text; a person's keyboard has no such key.
        var seen = string.Join(" ", Seen(desk, from).Split(' ').Where(e => !e.StartsWith("3:231@", StringComparison.Ordinal)));
        Assert.Equal("3:87@0=1 4:1@0=119 3:87@0=0 4:2@0=43459 4:4@0=-2103861264 5:1@0=-120", seen.Replace("4:1@0=87 ", "4:1@0=119 ", StringComparison.Ordinal),
            "a key with its text (Caps Lock or not), two scalars beyond ASCII, then the wheel");
        desk.Close();
    }
}
