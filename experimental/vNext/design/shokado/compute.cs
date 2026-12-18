// Direct SPIR-V control supplementing claude/probes/spirv-emit. One 64x1x1 group.
// Descriptor set 0 binding 0 = 64 tightly packed uints. dst[global.x] = global.x.
using System.Diagnostics;
using System.Runtime.InteropServices;

static byte[] Compute() {
    const uint main = 1, gid = 2, dst = 3, u = 4, v3 = 5, input = 6, count = 7,
        array = 8, block = 9, buffer = 10, element = 11, zero = 12, unit = 13, fn = 14,
        label = 15, xyz = 16, x = 17, address = 18;
    const uint storage = 12;
    var words = new List<uint> { 0x07230203, 0x00010600, 0, address+1, 0 };
    void Op(uint code, params uint[] args) {
        words.Add(((uint)(args.Length+1)<<16) | code);
        words.AddRange(args);
    }
    Op(17, 1); Op(14, 0, 1);
    Op(15, 5, main, 0x6e69616d, 0, gid, dst);
    Op(16, main, 17, 64, 1, 1);
    Op(71, gid, 11, 28); Op(71, array, 6, 4);
    Op(71, block, 2); Op(72, block, 0, 35, 0);
    Op(71, dst, 34, 0); Op(71, dst, 33, 0);
    Op(21, u, 32, 0); Op(23, v3, u, 3); Op(32, input, 1, v3); Op(59, input, gid, 1);
    Op(43, u, count, 64); Op(28, array, u, count); Op(30, block, array);
    Op(32, buffer, storage, block); Op(59, buffer, dst, storage);
    Op(32, element, storage, u); Op(43, u, zero, 0);
    Op(19, unit); Op(33, fn, unit);
    Op(54, unit, main, 0, fn); Op(248, label);
    Op(61, v3, xyz, gid); Op(81, u, x, xyz, 0);
    Op(65, element, address, dst, zero, x); Op(62, address, x);
    Op(253); Op(56);
    return MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(words)).ToArray();
}

Directory.CreateDirectory("out/ours");
var times = new double[200];
byte[] bytes = [];
for (var i = -32; i < times.Length; i++) {
    var start = Stopwatch.GetTimestamp();
    bytes = Compute();
    if (i >= 0) times[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
}
Array.Sort(times);
File.WriteAllBytes("out/ours/shape.comp.spv", bytes);
Console.WriteLine($"compute {bytes.Length} B us min/median/p90/max x200 after 32 warmups {times[0]:F2}/{times[100]:F2}/{times[180]:F2}/{times[199]:F2}");
