using System.Globalization;

namespace Puck.Compiler;

/// <summary>What a call takes by the price model in nanoseconds, and how that goes on where nobody knows how often a loop turns (<see cref="Cost.IsUnknown"/>). The board,
/// the reference and every other list say it in these words.</summary>
/// <param name="Call">The whole time, or without that of the loop that <paramref name="Each"/> is for.</param>
/// <param name="Each">The time of each element or turn.</param>
readonly record struct CallTime(double Call, double Each, CallTime.Kinds Kind) {
    public enum Kinds {
        /// <summary>Every loop has a limit, or a number of turns that was counted.</summary>
        Whole,
        /// <summary>A loop goes on for each element that the caller gives.</summary>
        Elements,
        /// <summary>A loop ends by its data, such as that of <c>Integers.gcd</c>.</summary>
        Turns,
        /// <summary><see cref="Call"/> is the time where each loop without a limit has <see cref="Cost.Few"/> turns. So it stands where such loops lie in each other and no element
        /// takes as much as the one before. Past a second it says only that they multiply, and stands as <see cref="NoLimit"/>.</summary>
        Nested,
        /// <summary>Nobody knows how long it takes at the longest.</summary>
        NoLimit,
    }

    /// <summary>What stands for a time where nobody knows one.</summary>
    public const string Unknown = "no limit known";
    const string Element = " each", Turn = " a turn";
    const double Second = 1e12;
    static readonly string Several = $" at {Cost.Few} each";
    /// <summary>The turns at which two times of loops that end by their data are compared.</summary>
    const int Compared = 10;
    /// <summary>Whether elements take more the more there are: a hundred more takes a tenth longer than the hundred before, and that is a twentieth of the whole. Where loops of std lie in
    /// each other it is a fifth of the whole and more, and elsewhere a cycle or two that the code before the loop leaves over.</summary>
    static bool Grows(double few, double many, double more) => more - many - (many - few) is var over && over > (many - few) / 10 && over > few / 20;

    public static readonly CallTime NoLimit = new(double.PositiveInfinity, 0, Kinds.NoLimit);
    public static CallTime Of(ulong picoseconds) => picoseconds == ulong.MaxValue ? NoLimit : new(picoseconds / 1e3, 0, Kinds.Whole);
    /// <summary>A time for which the price model was asked once, with <see cref="Cost.Few"/> turns for each loop of which nobody knows how often it turns, if there was one.</summary>
    public static CallTime Of(ulong picoseconds, bool isUnknown) => !isUnknown ? Of(picoseconds) : picoseconds < Second ? new(picoseconds / 1e3, 0, Kinds.Nested) : NoLimit;

    /// <summary>Asks the price model as often as it takes to know how the time goes on.</summary>
    /// <param name="run">The picoseconds of a call where unknown loops have so many elements, and those that end by their data so many turns, or their limit. With it whether there are such loops.</param>
    public static CallTime Of(Func<ulong?, double?, (ulong Time, bool IsUnknown, bool IsTurned)> run) {
        var once = run(null, null);
        if (once.IsUnknown) {
            double At(ulong elements) => run(elements, null).Time is not ulong.MaxValue and var time ? time : double.PositiveInfinity;
            var (few, many, more) = (At(Cost.Few), At(Cost.Many), At(Cost.Many + Cost.Few));
            if (double.IsInfinity(few)) return NoLimit;
            if (double.IsInfinity(more) || Grows(few, many, more)) return Of((ulong)few, true);
            var each = Math.Max(0, (many - few) / Cost.Few);
            return new(Math.Max(0, few - Cost.Few * each) / 1e3, each / 1e3, Kinds.Elements);
        }
        if (once.IsTurned) {
            var (ten, twenty) = (run(null, 10).Time, run(null, 20).Time);
            var turn = ((double)twenty - ten) / 10;
            return new(Math.Max(0, ten - 10 * turn) / 1e3, turn / 1e3, Kinds.Turns);
        }
        return Of(once.Time);
    }

    /// <summary>This longest time, no part of which is less than that of <paramref name="usual"/>, though scheduling can save a cycle or two. The usual turns of a loop
    /// that ends by its data say nothing of the longest, which goes to the limit.</summary>
    public CallTime AtLeast(CallTime usual) => Kind == usual.Kind || (Kind, usual.Kind) is (Kinds.Elements, Kinds.Whole) ? new(Math.Max(Call, usual.Call), Math.Max(Each, usual.Each), Kind) : this;

    /// <summary>The nanoseconds at so many elements, by which two times are compared.</summary>
    public double For(int elements) => Call + (Kind == Kinds.Turns ? Compared : elements) * Each;

    /// <summary>The time as it is written, and read again by <see cref="Read"/>: <paramref name="said"/> writes a number of nanoseconds.</summary>
    public string Text(Func<double, string> said) => Kind switch {
        Kinds.NoLimit => Unknown,
        Kinds.Nested => said(Call) + Several,
        Kinds.Elements when Each > 0 => $"{said(Call)} + {said(Each)}{Element}",
        Kinds.Turns when Each > 0 => $"{said(Call)} + {said(Each)}{Turn}",
        _ => said(Call),
    };
    public override string ToString() => Text(n => n.ToString("0.0", CultureInfo.InvariantCulture));

    public static CallTime Read(string text) {
        static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
        if (text == Unknown) return NoLimit;
        if (text.EndsWith(Several, StringComparison.Ordinal)) return new(Number(text[..^Several.Length]), 0, Kinds.Nested);
        if (text.Split(" + ") is not [var call, var more]) return new(Number(text), 0, Kinds.Whole);
        var (kind, words) = more.EndsWith(Turn, StringComparison.Ordinal) ? (Kinds.Turns, Turn) : (Kinds.Elements, Element);
        return new(Number(call), Number(more[..^words.Length]), kind);
    }
}
