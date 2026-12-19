using System.Buffers.Binary;
using System.Collections.Concurrent;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Lengths and counts the stub is given, each made wrong: it refuses, and reads and writes nothing outside what it was given.</summary>
public static partial class StubLaws {
    /// <summary>
    /// A node plan with any one of its words made as large as it goes, or any one of its 16-bit counts, or cut short at any byte: the stub maps it
    /// or refuses it, and never ends on a read outside it. The bytes hash to their name, so this is a publisher's broken plan, not a damaged one.
    /// </summary>
    [Law("stub/plan-bounds", Slow = true)]
    public static void PlanBounds() {
        var nodes = Nodes.Make();
        var store = Path.Combine(Fresh("plan-bounds"), "store");
        nodes.PutAll(store);
        var plan = nodes.First;
        Assert.Equal(0, Run("map", store, Hex(nodes.FirstName)).Exit, "the plan as it is");
        var wrong = new List<(string What, byte[] Bytes)>();
        foreach (var value in new[] { uint.MaxValue, 0x7FFFFFFFu, 0x10000u }) {
            for (var at = 0; at + 4 <= plan.Length; at++) {
                var bytes = plan.ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);
                wrong.Add(($"{value:x} at {at}", bytes));
            }
        }
        for (var at = 0; at + 2 <= plan.Length; at++) {
            var bytes = plan.ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), ushort.MaxValue);
            wrong.Add(($"ffff at {at}", bytes));
        }
        wrong.AddRange(Enumerable.Range(0, plan.Length).Select(n => ($"cut to {n}", plan[..n])));
        var broken = new ConcurrentBag<string>();
        Parallel.ForEach(wrong, new ParallelOptions { MaxDegreeOfParallelism = 12 }, w => {
            lock (wrong) {
                Put(store, w.Bytes);
            }
            var ran = Run("map", store, Hex(Digest.Of(w.Bytes)));
            if (ran.Exit is not (0 or 1)) {
                broken.Add($"{w.What}: exit {ran.Exit:x}");
            }
        });
        Console.WriteLine($"{wrong.Count} plans of {plan.Length} bytes");
        Assert.True(broken.IsEmpty, $"{broken.Count} plans ended the stub: {string.Join(", ", broken.Order(StringComparer.Ordinal).Take(20))}");
    }

    /// <summary>A channel name longer than a channel's 32 bytes is refused (REL05), by the first install and by head, before it goes into a request.</summary>
    [Law("stub/channel-bounds", Slow = true)]
    public static void ChannelBounds() {
        var store = Path.Combine(Fresh("channel-bounds"), "store");
        foreach (var name in new[] { new string('a', 33), new string('a', 900), "", "Test", "a/../b" }) {
            Says(Run("first", store, "127.0.0.1:1", name, new string('0', 64)), 1, "refused REL05\n", $"the first install of a channel of {name.Length} bytes");
            Says(Run("head", "127.0.0.1:1", name), 1, "refused REL05\n", $"the head of a channel of {name.Length} bytes");
        }
    }
}
