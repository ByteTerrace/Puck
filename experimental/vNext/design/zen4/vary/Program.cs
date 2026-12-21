// Which part of the Zen 2 core sets the price of the long products: each function of spec/best.puck on its probe's cases, priced with one
// part of the core changed at a time, against the Deck's column of spec/best.txt. From experimental/vNext, with another best.txt if given:
//   dotnet run --project design/zen4/vary -c Release -- . [best.txt]
using System.Globalization;
using Puck.Compiler;
using Puck.Compiler.X64;

var root = Path.GetFullPath(args[0]);
var deck = File.ReadAllLines(args.Length > 1 ? args[1] : Path.Combine(root, "spec", "best.txt")).Where(l => !l.StartsWith('#') && l.Trim().Length > 0)
    .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 5 && double.TryParse(p[3], CultureInfo.InvariantCulture, out _))
    .ToDictionary(p => p[0].Replace('.', '_').ToLowerInvariant(), p => double.Parse(p[3], CultureInfo.InvariantCulture));
var made = new Session().Compile([.. Files.Find([Path.Combine(root, "src", "std")]).Select(f => Files.Read(root, f)), Files.Read(root, Path.Combine("spec", "best.puck"))], true);
if (made.All.Count > 0) throw new InvalidOperationException(string.Join("\n", made.All.Take(5)));

var z = Zen2.Core;
Core With(int? dispatch = null, (int, int)? high = null, Row? rows = null) => new() {
    Name = z.Name, Clock = z.Clock, Dispatch = dispatch ?? z.Dispatch, Operations = z.Operations, Reorder = z.Reorder, Renames = z.Renames, Queues = z.Queues, Depth = z.Depth,
    Loads = z.Loads, Stores = z.Stores, Jumps = z.Jumps, Kept = z.Kept, Load = z.Load, Forward = z.Forward, Divide = z.Divide,
    High = high ?? z.High, Scatter = z.Scatter, Miss = z.Miss, Rows = rows ?? z.Rows, Fuses = z.Fuses,
};
Row Changed(Func<Instruction, bool> which, Func<Timing, Timing> change) => (in Instruction i) => which(i) ? change(z.Rows(i)) : z.Rows(i);
bool Constant(Instruction i) => i.Map == 0 && i.Opcode is >= 0xB8 and < 0xC0;
bool Product(Instruction i) => i.Map == 2 && i.Opcode == 0xF6 || i.Map == 0 && i.Opcode == 0xF7 && i.Extension is 4 or 5;
(string Name, Core Core)[] cores = [
    ("as it is", z), ("dispatches 6", With(dispatch: 6)), ("high half takes no ALU", With(high: (z.High.Places, 0))),
    ("a constant takes no ALU", With(rows: Changed(Constant, t => t with { Places = 0 }))),
    ("dispatches 6, products hold 2", With(dispatch: 6, rows: Changed(Product, t => t with { Holds = 2 }))),
];
string[] shown = ["rotations_turn", "places_point_out", "places_point_in", "places_inverse", "rotations_join", "places_join"];
Console.WriteLine($"{"Zen 2",-30} {string.Join(" ", shown.Select(s => $"{s.Split('_', 2)[0][..3]}.{s.Split('_', 2)[1],-10}"))} all: mean, within 15%");
Console.WriteLine($"{"the Deck",-30} {string.Join(" ", shown.Select(s => $"{deck[s],-14:0.0}"))}");
foreach (var (name, core) in cores) {
    var priced = Usuals.Price(made.Modules, made.Modules["Best"], core, Tier.Low).Where(p => deck.ContainsKey(p.Function)).ToDictionary(p => p.Function, p => p.Usual / 1000.0 * core.Gigahertz);
    var errors = priced.Select(p => Math.Abs(p.Value / deck[p.Key] - 1)).ToList();
    Console.WriteLine(FormattableString.Invariant($"{name,-30} {string.Join(" ", shown.Select(s => $"{priced[s],6:0.0} {100 * (priced[s] / deck[s] - 1),4:+0;-0}%  "))} {100 * errors.Average():0.00}%, {errors.Count(e => e <= 0.15)} of {errors.Count}"));
}
