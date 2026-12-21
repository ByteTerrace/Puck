using System.Diagnostics;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Laws;
// A quick look only: probe.puck's deposits and Zorder.key2, made for the low end (a constant mask lowered) and for the upper end (pdep and
// pext kept), as nanoseconds a round with the draw taken away. Run from experimental/vNext.
var (root, probe) = (args[0], args[1]);
string[] roots = ["keys", "cells", "draws", "deposits", "extracts", "deposit_loops", "extract_loops"];
Native Load(Tier tier) {
    var sources = Files.Find([Path.Combine(root, "src", "std")]).Select(f => Files.Read(root, f)).ToList();
    sources.Add(new Source("probe.puck", File.ReadAllText(probe)));
    var made = new Session().Compile(sources, false);
    if (!made.Succeeded) throw new Exception(string.Join("\n", made.Diagnostics.Take(3)));
    var linked = Bodies.Linked(made.Modules["Probe"].Pir!, roots, n => made.Modules.GetValueOrDefault(n)?.Pir);
    return Native.Load(Inliner.Run(WorkedOut.In(linked), roots), roots, tier: tier);
}
var (low, upper) = (Load(Tier.Low), Load(Tier.Upper));
if (Environment.GetEnvironmentVariable("DUMP") is { } dump) {
    foreach (var (x, name) in new[] { (low, "low"), (upper, "upper") }) {
        var f = x.Code.Function(dump);
        File.WriteAllBytes(Path.Combine("out", $"{dump}.{name}.bin"), x.Code.Text[f.Offset..(f.Offset + f.Size)]);
    }
    return;
}
const int Rounds = 200000;
double Best(Func<long> run) {
    var best = double.MaxValue;
    for (var k = 0; k < 7; k++) {
        var clock = Stopwatch.StartNew();
        run();
        best = Math.Min(best, clock.Elapsed.TotalNanoseconds / Rounds);
    }
    return best;
}
double Turns(Func<double> one) => Enumerable.Range(0, 3).Sum(_ => one()) / 3;
Console.WriteLine($"{Brand()}: ns a round, the draw taken away (best of 7 runs of {Rounds}, three turns)\n");
double Key(Native x) => Turns(() => Best(() => x.Call("keys", 1, Rounds)) - Best(() => x.Call("cells", 1, Rounds)));
Console.WriteLine($"{"Zorder.key2",-34} {"low end",8} {"upper end",10}\n{"",-34} {Key(low),8:0.00} {Key(upper),10:0.00}");
Console.WriteLine($"\n{"mask (set bits)",-34} {"pdep",8} {"pext",8} {"dep loop",9} {"ext loop",9}");
foreach (var mask in new ulong[] { 0x8000000000000001, 0x0101010101010101, 0x000101010101017E, 0x00FF00FF00FF00FF, 0x5555555555555555, 0xFFFFFFFFFFFF0000 }) {
    double How(string f) => Turns(() => Best(() => low.Call(f, 1, (long)mask, Rounds)) - Best(() => low.Call("draws", 1, (long)mask, Rounds)));
    Console.WriteLine($"{$"{mask:X16} ({ulong.PopCount(mask)})",-34} {How("deposits"),8:0.00} {How("extracts"),8:0.00} {How("deposit_loops"),9:0.00} {How("extract_loops"),9:0.00}");
}
static string Brand() {
    var s = "";
    for (var leaf = 0x80000002u; leaf <= 0x80000004u; leaf++) {
        var (a, b, c, d) = System.Runtime.Intrinsics.X86.X86Base.CpuId((int)leaf, 0);
        foreach (var r in new[] { a, b, c, d }) s += string.Concat(BitConverter.GetBytes(r).Where(x => x != 0).Select(x => (char)x));
    }
    return s.Trim();
}
