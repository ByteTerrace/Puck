namespace Puck.Laws;

/// <summary>What the claims of the checker in Puck met while drawn programs ran, by the rule that made each (<see cref="StepWitness.Rules"/>).</summary>
public sealed class Beliefs {
    /// <summary>How many programs were drawn, and how many of them the checker took as drawn, refusing neither their syntax nor a name.</summary>
    public (int Drawn, int AsDrawn) Programs;
    /// <summary>Constant-argument calls folded to their results during compilation.</summary>
    public int Folded { get; set; }

    readonly Dictionary<string, (long Tried, long Low, long High)> rules = new(StringComparer.Ordinal);

    internal void Add(StepWitness witness) => Add(witness.Rules);

    public void Add(Beliefs other) {
        Folded += other.Folded;
        Add(other.rules);
    }

    void Add(Dictionary<string, (long Tried, long Low, long High)> met) {
        foreach (var (rule, o) in met) {
            var t = rules.GetValueOrDefault(rule);
            rules[rule] = (t.Tried + o.Tried, t.Low + o.Low, t.High + o.High);
        }
    }

    public override string ToString() {
        static string Share(long n, long all) => $"{100.0 * n / all:0.0}";
        return $"{Programs.AsDrawn} of {Programs.Drawn} drawn programs accepted; {Folded} calls folded; {rules.Count} rules put to a value; "
            + "tried, and % at the low and the high end: " + string.Join(", ", rules.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key} {r.Value.Tried} {Share(r.Value.Low, r.Value.Tried)} {Share(r.Value.High, r.Value.Tried)}"));
    }
}
