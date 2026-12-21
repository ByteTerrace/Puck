using System.Diagnostics;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Laws;
// A quick look only: each form of Boards' sliding attacks, made for the low end (extract lowered to plain operations) and for the upper end
// (pext and pdep kept), as nanoseconds a round with the draw taken away. Run from experimental/vNext.
var (root, probe) = (args[0], args[1]);
string[] forms = ["rooks_extracted", "rooks_kindergarten", "rooks_filled", "bishops_extracted", "bishops_kindergarten", "bishops_filled"];
string[] eights = ["rooks8_extracted", "rooks8_kindergarten", "rooks8_filled", "bishops8_extracted", "bishops8_kindergarten", "bishops8_filled"];
string[] roots = ["draws", "draws8", .. forms, .. eights];
Native Load(Tier tier) {
    var sources = Files.Find([Path.Combine(root, "src", "std")]).Select(f => Files.Read(root, f)).ToList();
    sources.Add(new Source("probe.puck", File.ReadAllText(probe)));
    sources.Add(new Source("extracted.puck", File.ReadAllText(Path.Combine(Path.GetDirectoryName(probe)!, "extracted.puck"))));
    var made = new Session().Compile(sources, false);
    if (!made.Succeeded) throw new Exception(string.Join("\n", made.Diagnostics.Take(3)));
    var linked = Bodies.Linked(made.Modules["Probe"].Pir!, roots, n => made.Modules.GetValueOrDefault(n)?.Pir);
    return Native.Load(Inliner.Run(WorkedOut.In(linked), roots), roots, tier: tier);
}
var (low, upper) = (Load(Tier.Low), Load(Tier.Upper));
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
double Round(Native x, string form, string draws = "draws") => Turns(() => Best(() => x.Call(form, 1, Rounds)) - Best(() => x.Call(draws, 1, Rounds)));
Console.WriteLine($"{Brand()}: ns a round, the draw taken away (best of 7 runs of {Rounds}, three turns)\n");
Console.WriteLine($"{"form",-24} {"low end",8} {"upper end",10}");
foreach (var form in forms) Console.WriteLine($"{form,-24} {Round(low, form),8:0.00} {Round(upper, form),10:0.00}");
Console.WriteLine($"\neight pieces a round, each looked up on its own (the filled forms fill all eight at once): ns a round, the eight draws taken away\n");
Console.WriteLine($"{"form",-24} {"low end",8} {"upper end",10}");
foreach (var form in eights) Console.WriteLine($"{form,-24} {Round(low, form, "draws8"),8:0.00} {Round(upper, form, "draws8"),10:0.00}");
static string Brand() {
    var s = "";
    for (var leaf = 0x80000002u; leaf <= 0x80000004u; leaf++) {
        var (a, b, c, d) = System.Runtime.Intrinsics.X86.X86Base.CpuId((int)leaf, 0);
        foreach (var r in new[] { a, b, c, d }) s += string.Concat(BitConverter.GetBytes(r).Where(x => x != 0).Select(x => (char)x));
    }
    return s.Trim();
}
