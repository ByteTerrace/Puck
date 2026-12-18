// Executable counterexample to core.md:50-51,179,798. Synthetic one-axis stick.
// Same bytes through tick 10000. Switch under a neutral stick, then resume.
// Hash all 10000 digests together to compare the complete trace across hosts.
using System.Security.Cryptography;
using static System.Buffers.Binary.BinaryPrimitives;

static byte[] H(byte[] b) => SHA256.HashData(b);
static long Mul(long a, long b) {
    long q = Math.DivRem(a*b, 65536, out var r); // products here fit
    long d = Math.Abs(r);
    return q + (d > 32768 || d == 32768 && (q & 1) != 0 ? Math.Sign(r) : 0);
}

var layout = H("shape.pos vec2@0,vel vec2@16"u8.ToArray()); // shared stand-in descriptor
var input = new byte[24];
var chain = new byte[32];
var runs = new List<byte[][]>();
foreach (bool stale in new[] {false, true}) {
    chain = new byte[32];
    var trace = new byte[10000][];
    long x = 0, v = 0, accel = 262; // 0.004 in Q48.16
    for (int t = 1; t <= trace.Length; t++) {
        // tick | plan | n=1 | seat=0 | x | y=0 | buttons=0 | m=0
        WriteUInt64LittleEndian(input, (ulong)t);
        WriteUInt32LittleEndian(input.AsSpan(8), t == 5000 ? 1u : 0u);
        input[12] = 1;
        short stick = (short)(t <= 5000 ? 0 : t % 2 == 1 ? 32767 : -32768);
        WriteInt16LittleEndian(input.AsSpan(16), stick);
        chain = H([..chain, ..input]);
        if (input[8] == 1) accel = stale ? 262 : 393; // table[1] names A vs B (0.006)
        v = Mul(v,58982) + Mul(2L*stick,accel);
        x = Math.Clamp(x+v,-65536,65536);
        var block = new byte[32];
        WriteInt64LittleEndian(block,x);
        WriteInt64LittleEndian(block.AsSpan(16),v);
        trace[t-1] = H([..layout, ..input.AsSpan(0,8), ..H(block)]);
        if (t == 5001) Console.WriteLine($"stale={stale} x={x} v={v}");
    }
    Console.WriteLine($"chain={Convert.ToHexString(chain)} trace={Convert.ToHexString(H(trace.SelectMany(b=>b).ToArray()))}");
    runs.Add(trace);
}
Console.WriteLine("first unequal tick=" + (1+Enumerable.Range(0,10000).First(i=>!runs[0][i].SequenceEqual(runs[1][i]))));

// A legal interleaving under a single release-published index. Even an acquire cannot pin the pair.
int[] ring = [0,1,2];
int newest = Volatile.Read(ref ring[2]);
int xPart = ring[(newest-1)%3];
Volatile.Write(ref ring[0],3);
Volatile.Write(ref ring[1],4);
int yPart = ring[(newest-1)%3];
Console.WriteLine($"previous snapshot expected (1,1), read ({xPart},{yPart})");

// §3 interpretation: live count, LIFO free_head, generation increments on allocation.
// Fill with zeros, free all but k in descending order. Which k is live?
var pools = new HashSet<string>();
for (int k=1; k<40; k++) {
    var pool = new byte[8+40*4+40];
    for (int i=0; i<40; i++) { pool[0]++; pool[8+4*i]++; }
    for (int i=39; i>=0; i--) if (i!=k) { pool[0]--; pool[4]=(byte)i; }
    pools.Add(Convert.ToHexString(pool));
}
Console.WriteLine($"39 different live sets -> {pools.Count} distinct pool encodings");
// Under §7 keep handle (1,1) in a different instance, free 1, shrink 2->1,
// grow 1->2 (new slots zeroed), insert and increment generation on allocation.
uint old = 1, afterGrowth = 0;
Console.WriteLine($"stale handle resurrected with naive generation reset: {old == ++afterGrowth}");
