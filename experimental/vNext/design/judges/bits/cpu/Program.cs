using System.Runtime.Intrinsics.X86;
// cpu <instructions.txt>: compares the model of each instruction with this processor. It needs nothing of vNext built.
var name = string.Concat(Enumerable.Range(0, 3).SelectMany(i => { var (a, b, c, d) = X86Base.CpuId(unchecked((int)0x80000002) + i, 0); return new[] { a, b, c, d }; }).SelectMany(BitConverter.GetBytes).Where(b => b != 0).Select(b => (char)b)).Trim();
var all = File.ReadAllLines(args[0]).Where(l => l.Length > 0).ToArray(); var bad = all.Sum(Cpus.Check);
Console.WriteLine($"{name}: {all.Length} instructions compared, 4000 states each, {bad} differ");
return bad == 0 ? 0 : 1;
