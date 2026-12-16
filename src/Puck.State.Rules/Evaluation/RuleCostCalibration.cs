using System.Globalization;
using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.State.Rules;

/// <summary>What one priced quantity of the work sheet costs on one device, in picoseconds, measured by
/// <c>puck bench calibrate rules</c> over compiled rules on the closure evaluator. The sheet counts work in units
/// (<see cref="RuleWorkContributor"/>); a calibration turns those counts into time, so a world's realistic tick is compared
/// with a share of the tick period rather than with a unit ceiling resting on a guessed nanosecond a unit. Besides the
/// unit kinds it prices the two fixed costs the units leave out, judging one binding (the evaluator's visit, its frame
/// and its verdict) and firing once (the journal scope, the latch and the commit), and it prices a door
/// (<see cref="RuleWorkBudget.DoorUnits"/> units on the sheet) apart from the element work around it, so the sheet's
/// fixed weight for a cell write is replaced by what a write measures.</summary>
/// <param name="Setup">Picoseconds per setup unit: one key a sweep snapshots, or one distance test an interaction
/// charges before its evaluations.</param>
/// <param name="Binding">Picoseconds per binding judged, beyond the units its gate prices.</param>
/// <param name="Check">Picoseconds per check unit: an operand read, an operation or a comparison of a gate or local.</param>
/// <param name="Firing">Picoseconds per firing, beyond the units its effects price.</param>
/// <param name="Door">Picoseconds per door an effect charges (<see cref="IRuleEffect.Doors"/>): an arena cell write,
/// an effect arm's dispatch.</param>
/// <param name="Effect">Picoseconds per effect unit that is not a door: a source's operand reads and operations, a
/// transform's element moves, the host's commit work.</param>
/// <param name="Host">Picoseconds per unit of the host's own passes beside the rules that run no program
/// (<see cref="RuleHostWork.Units"/>): a slot a decision's perception image visits as it freezes, and each unit its
/// neighbourhood's rebuild spends keying, sorting and grouping points. Measured by <c>puck bench calibrate rules</c>' host leg. A
/// host pass that evaluates a program (a flock affinity) runs on the rule evaluator and is priced at
/// <paramref name="Binding"/> and <paramref name="Check"/>.</param>
/// <param name="Growth">Picoseconds per arena growth unit: copying, clearing and re-addressing a changed row's cells,
/// or taking the change back, measured against the work the storage performed
/// (<see cref="StateArena.ReservationWorkCharged"/>) and applied to the price admission charges
/// (<see cref="ArenaReservation.Price"/>), which bounds that work.</param>
/// <param name="Build">What measured these figures (the device, the build's version and commit, the date), as the
/// bench wrote it; absent for figures an author wrote by hand.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RuleCostCalibration(
    long Setup,
    long Binding,
    long Check,
    long Firing,
    long Door,
    long Effect,
    long Host,
    long Growth,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)][property: DocumentText("what measured a rule cost calibration")] string? Build = null
) {
    /// <summary>The picoseconds the unit ceiling this replaces assumed every unit costs, 1.6 ns.</summary>
    public const long UncalibratedPicosecondsPerUnit = 1_600L;

    /// <summary>Gets the figures a device no calibration names is priced at when no device of the world is
    /// calibrated: every unit at <see cref="UncalibratedPicosecondsPerUnit"/>, a door at its units' worth, and no fixed
    /// binding or firing cost, the assumption the unit ceiling made. They are not measured and so are not proved
    /// conservative.</summary>
    public static RuleCostCalibration Uncalibrated { get; } = new(
        Binding: 0L,
        Check: UncalibratedPicosecondsPerUnit,
        Door: (UncalibratedPicosecondsPerUnit * RuleWorkBudget.DoorUnits),
        Effect: UncalibratedPicosecondsPerUnit,
        Firing: 0L,
        Growth: UncalibratedPicosecondsPerUnit,
        Host: UncalibratedPicosecondsPerUnit,
        Setup: UncalibratedPicosecondsPerUnit
    );

    /// <summary>Returns why the figures cannot price anything (a negative figure), or <see langword="null"/>.</summary>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    public string? Refusal() => (((Setup | Binding | Check | Firing | Door | Effect | Host | Growth) < 0L)
        ? "a rule cost calibration's figures are picoseconds and cannot be negative"
        : null);
    /// <summary>Returns what one line costs in time: its check (setup, bindings judged and check units) and its firing
    /// (firings, doors and the other effect units), at its price and at its worst case.</summary>
    /// <param name="line">The line, priced in units.</param>
    /// <returns>The line with <see cref="RuleWorkContributor.CheckUnits"/>, <see cref="RuleWorkContributor.FiringUnits"/>,
    /// <see cref="RuleWorkContributor.WorkUnits"/> and <see cref="RuleWorkContributor.WorstUnits"/> in picoseconds.</returns>
    public RuleWorkContributor Time(RuleWorkContributor line) {
        var check = (((line.SetupUnits * Setup) + (line.Judged * RuleWork.Known(units: Binding))) + ((line.Judged * line.Cost.Check) * Check));
        var fire = OneFiring(cost: line.Cost);
        var firing = (line.Firings * fire);
        var worst = ((((line.Cost.Setup * Setup) + (line.Multiplier * RuleWork.Known(units: Binding))) + ((line.Multiplier * line.Cost.Check) * Check))
            + (line.WorstFirings * fire));

        return line with { CheckUnits = check, FiringUnits = firing, WorkUnits = (check + firing), WorstUnits = worst };
    }
    /// <summary>Returns what one line costs in time on every tick of play, whatever the players do: its recurring
    /// judgements (<see cref="RuleWorkContributor.RecurringJudged"/>, with their setup) and its recurring firings
    /// (<see cref="RuleWorkContributor.RecurringFirings"/>), the part of a realistic tick the line spends before any
    /// change (<see cref="Price"/>).</summary>
    /// <param name="line">The line, priced in units.</param>
    /// <returns>The line with <see cref="RuleWorkContributor.CheckUnits"/>, <see cref="RuleWorkContributor.FiringUnits"/>
    /// and <see cref="RuleWorkContributor.WorkUnits"/> in picoseconds of what recurs, and its worst case timed as
    /// <see cref="Time"/> times it.</returns>
    public RuleWorkContributor Recurring(RuleWorkContributor line) {
        var timed = Time(line: line);
        var check = (((line.RecurringSetupUnits * Setup) + (line.RecurringJudged * RuleWork.Known(units: Binding))) + ((line.RecurringJudged * line.Cost.Check) * Check));
        var firing = (line.RecurringFirings * OneFiring(cost: line.Cost));

        return timed with { CheckUnits = check, FiringUnits = firing, WorkUnits = (check + firing) };
    }

    // One firing: its fixed cost, its doors at the door figure, and the rest of its units at the element figure.
    private RuleWork OneFiring(RuleCost cost) => ((RuleWork.Known(units: Firing) + (cost.Doors * RuleWork.Known(units: Door))) + (cost.EffectElements * Effect));

    /// <summary>Returns what the host's own passes beside the rules cost, in picoseconds: their units at
    /// <see cref="Host"/>, and each program they evaluate at <see cref="Binding"/> with its check units at
    /// <see cref="Check"/>.</summary>
    /// <param name="work">The passes' work.</param>
    /// <returns>The picoseconds, or a bound nothing prices.</returns>
    public RuleWork HostTime(RuleHostWork work) => (((work.Units * Host) + (work.Evaluations * Binding)) + (work.EvaluationChecks * Check));
    /// <summary>Returns what one firing of a line costs with the judgement that opened it, in picoseconds: the price a
    /// tick's firing allowance charges (<see cref="RuleTickAllowance"/>).</summary>
    /// <param name="line">The line, priced in units.</param>
    /// <returns>The picoseconds, or <see cref="long.MaxValue"/> for a cost nothing prices.</returns>
    public long FiringPicoseconds(RuleWorkContributor line) {
        var price = ((RuleWork.Known(units: Binding) + (line.Cost.Check * Check)) + OneFiring(cost: line.Cost));

        return (price.IsKnown ? price.Units : long.MaxValue);
    }
    /// <summary>Returns a tick's price in time. Admission holds the realistic tick (<see cref="RuleTickPrice.Tick"/>):
    /// what recurs on every tick of play, every line's <see cref="RuleWorkContributor.RecurringCheckUnits"/> and
    /// <see cref="RuleWorkContributor.RecurringFiringUnits"/> tallied through the exclusion tree
    /// (<see cref="RuleWorkBudget.Tally"/>), plus the host's own passes, plus the dearest answer any one line gives the
    /// changes one tick can bring: one change in each independent share of its sweep
    /// (<see cref="RuleWorkContributor.IndependentChanges"/>), capped by every binding judged and fired. A tick whose changes cost more spreads its firings over the following ticks at run time
    /// (<see cref="RuleTickAllowance"/>). The sheet's own total, one change at every line at once, and the worst case,
    /// every binding of every line, are reported beside it.</summary>
    /// <param name="lines">The sheet's lines, priced in units.</param>
    /// <param name="writers">Per cell, the firings that can write it and their places (<see cref="RuleWorkBudget.CountWriters"/>).</param>
    /// <param name="host">The work one tick of play spends in the passes the host runs beside the rules.</param>
    /// <param name="worstHost">The work those passes spend when all of it falls in one tick, which the worst case
    /// reads; <see langword="null"/> when that is <paramref name="host"/>.</param>
    /// <returns>The price.</returns>
    public RuleTickPrice Price(IReadOnlyList<RuleWorkContributor> lines, IReadOnlyDictionary<(int RowOrdinal, CellKey Key), RuleCellWriters> writers, RuleHostWork host, RuleHostWork? worstHost = null) {
        ArgumentNullException.ThrowIfNull(argument: lines);
        ArgumentNullException.ThrowIfNull(argument: writers);

        var timed = new RuleWorkContributor[lines.Count];
        var recurring = new RuleWorkContributor[lines.Count];
        var hostTime = HostTime(work: host);
        var worst = HostTime(work: (worstHost ?? host));
        var dearest = RuleWork.Zero;
        var dearestName = string.Empty;
        var recurringChecks = hostTime;

        for (var index = 0; (index < timed.Length); index++) {
            var line = lines[index];

            timed[index] = Time(line: line);
            worst += timed[index].WorstUnits;
            recurring[index] = Recurring(line: line);
            recurringChecks += recurring[index].CheckUnits;

            var change = Answer(recurring: recurring[index], timed: timed[index]);

            if (RuleWork.Compare(left: change, right: dearest) > 0) {
                dearest = change;
                dearestName = line.Name;
            }
        }

        var recurringTotal = (RuleWorkBudget.Tally(contributors: recurring, writers: writers).Work + hostTime);

        return new RuleTickPrice(
            Changes: RuleTime.FromPicoseconds(picoseconds: (RuleWorkBudget.Tally(contributors: timed, writers: writers).Work + hostTime)),
            DearestChange: RuleTime.FromPicoseconds(picoseconds: dearest),
            DearestChangeLine: dearestName,
            Recurring: RuleTime.FromPicoseconds(picoseconds: recurringTotal),
            RecurringChecks: RuleTime.FromPicoseconds(picoseconds: recurringChecks),
            Tick: RuleTime.FromPicoseconds(picoseconds: (recurringTotal + dearest)),
            Worst: RuleTime.FromPicoseconds(picoseconds: worst)
        );
    }
    /// <summary>Returns a line's answer to the changes one tick can bring, in picoseconds: what one change costs beyond
    /// what recurs, once in each independent share of its sweep (<see cref="RuleWorkContributor.IndependentChanges"/>:
    /// a change at each member of a family it sweeps, at each body that moves), and never more than every binding
    /// judged and fired. The dearest answer of any line is the realistic tick's second part
    /// (<see cref="RuleTickPrice.DearestChange"/>); an unpriced share is the dearest of all.</summary>
    /// <param name="line">The line, priced in units.</param>
    /// <returns>The picoseconds, or a bound nothing prices.</returns>
    public RuleWork Answer(RuleWorkContributor line) => Answer(recurring: Recurring(line: line), timed: Time(line: line));

    // The answer from a line's time and its recurring share, both already priced in picoseconds.
    private static RuleWork Answer(RuleWorkContributor timed, RuleWorkContributor recurring) {
        var change = ((timed.WorkUnits.IsKnown && recurring.WorkUnits.IsKnown)
            ? RuleWork.Known(units: Math.Max(val1: 0L, val2: (timed.WorkUnits.Units - recurring.WorkUnits.Units)))
            : timed.WorkUnits);

        if (change.IsKnown && (timed.IndependentChanges > 1L)) {
            var concurrent = Puck.Maths.BinaryIntegerFunctions.MultiplySaturating(left: change.Units, right: timed.IndependentChanges);

            change = RuleWork.Known(units: ((timed.WorstUnits.IsKnown && recurring.WorkUnits.IsKnown)
                ? Math.Min(val1: concurrent, val2: Math.Max(val1: change.Units, val2: (timed.WorstUnits.Units - recurring.WorkUnits.Units)))
                : concurrent));
        }

        return change;
    }

    /// <summary>Returns what an arena growth of <paramref name="units"/> costs.</summary>
    /// <param name="units">The growth units (<see cref="ArenaReservation.Price"/>).</param>
    /// <returns>The time.</returns>
    public RuleTime GrowthTime(long units) => RuleTime.FromPicoseconds(picoseconds: (RuleWork.Known(units: units) * Growth));
    /// <summary>Spells the figures as the <c>.puck</c> block a device profile carries.</summary>
    /// <returns>The block.</returns>
    public string Describe() => string.Create(
        provider: CultureInfo.InvariantCulture,
        handler: $"rules {{ setup: {Setup}, binding: {Binding}, check: {Check}, firing: {Firing}, door: {Door}, effect: {Effect}, host: {Host}, growth: {Growth}{((Build is null) ? string.Empty : $", build: \"{Build}\"")} }}"
    );
}
/// <summary>The work a host's own passes beside the rules spend in a tick, split by what prices it
/// (<see cref="RuleCostCalibration.HostTime"/>).</summary>
/// <param name="Units">The units of the passes that run no program (a decision's perception image and its
/// neighbourhoods), priced at <see cref="RuleCostCalibration.Host"/>.</param>
/// <param name="Evaluations">The programs those passes evaluate on the rule evaluator (a flock affinity, once for each
/// neighbour it weighs), each priced at <see cref="RuleCostCalibration.Binding"/>.</param>
/// <param name="EvaluationChecks">The check units those evaluations spend, priced at
/// <see cref="RuleCostCalibration.Check"/>.</param>
public readonly record struct RuleHostWork(RuleWork Units, RuleWork Evaluations, RuleWork EvaluationChecks) {
    /// <summary>Gets no work.</summary>
    public static RuleHostWork Zero { get; } = new(EvaluationChecks: RuleWork.Zero, Evaluations: RuleWork.Zero, Units: RuleWork.Zero);
    /// <summary>Gets the work's units summed whatever prices them, the count a unit sheet reports.</summary>
    public RuleWork TotalUnits => ((Units + Evaluations) + EvaluationChecks);

    /// <summary>Returns the work of two passes run in one tick, each quantity summed.</summary>
    /// <param name="left">The first pass's work.</param>
    /// <param name="right">The second pass's work.</param>
    /// <returns>The summed work.</returns>
    public static RuleHostWork operator +(RuleHostWork left, RuleHostWork right) => new(
        EvaluationChecks: (left.EvaluationChecks + right.EvaluationChecks),
        Evaluations: (left.Evaluations + right.Evaluations),
        Units: (left.Units + right.Units)
    );
}
/// <summary>One device's price of a tick of rules (<see cref="RuleCostCalibration.Price"/>).</summary>
/// <param name="Tick">The realistic tick admission holds to the budget: <paramref name="Recurring"/> plus
/// <paramref name="DearestChange"/>.</param>
/// <param name="Recurring">What recurs on every tick of play whatever changes, with the host's own passes.</param>
/// <param name="RecurringChecks">The judgements of <paramref name="Recurring"/> and the host's passes: the recurring work a firing allowance does not meter.</param>
/// <param name="DearestChange">The most any one line's answer to a tick's changes costs: one change in each
/// independent share of its sweep.</param>
/// <param name="DearestChangeLine">The line that answer is, or empty.</param>
/// <param name="Changes">The sheet's total, one change at every line in one tick: reported, never admitted.</param>
/// <param name="Worst">Every binding of every line judged and firing at once: reported, never admitted.</param>
public readonly record struct RuleTickPrice(RuleTime Tick, RuleTime Recurring, RuleTime RecurringChecks, RuleTime DearestChange, string DearestChangeLine, RuleTime Changes, RuleTime Worst) {
    /// <summary>Deconstructs the price into the admitted tick and the worst case.</summary>
    /// <param name="tick">The realistic tick.</param>
    /// <param name="worst">The worst case.</param>
    public void Deconstruct(out RuleTime tick, out RuleTime worst) {
        tick = Tick;
        worst = Worst;
    }
}
/// <summary>A bound on rule work in calibrated time: picoseconds on one device, a reachable operation nothing prices,
/// or a time no <see cref="long"/> holds. Kept apart from <see cref="RuleWork"/>, whose units are not time.</summary>
public readonly record struct RuleTime {
    private readonly RuleWork m_picoseconds;

    private RuleTime(RuleWork picoseconds) {
        m_picoseconds = picoseconds;
    }

    /// <summary>Gets no time.</summary>
    public static RuleTime Zero { get; } = new(picoseconds: RuleWork.Zero);
    /// <summary>Gets a value indicating whether the bound is a known time.</summary>
    public bool IsKnown => m_picoseconds.IsKnown;
    /// <summary>Gets the picoseconds of a known bound.</summary>
    /// <exception cref="InvalidOperationException">The bound is unmodeled or overflowed.</exception>
    public long Picoseconds => m_picoseconds.Units;

    /// <summary>Creates a known time.</summary>
    /// <param name="picoseconds">The picoseconds; a negative count is an overflow.</param>
    /// <returns>The bound.</returns>
    public static RuleTime Known(long picoseconds) => new(picoseconds: RuleWork.Known(units: picoseconds));

    // The tally's arithmetic is RuleWork's; only this type's own factory reads its result as time.
    internal static RuleTime FromPicoseconds(RuleWork picoseconds) => new(picoseconds: picoseconds);

    /// <summary>Orders two bounds by how long they could take: a known time, beneath an unmodeled bound, beneath an
    /// overflow.</summary>
    /// <param name="left">The left bound.</param>
    /// <param name="right">The right bound.</param>
    /// <returns>Negative, zero, or positive as <paramref name="left"/> orders before, with, or after it.</returns>
    public static int Compare(RuleTime left, RuleTime right) => RuleWork.Compare(left: left.m_picoseconds, right: right.m_picoseconds);
    /// <summary>Returns whether the bound is known and within a budget.</summary>
    /// <param name="budgetPicoseconds">The budget.</param>
    /// <returns><see langword="true"/> when the time is known to fit.</returns>
    public bool Fits(long budgetPicoseconds) => m_picoseconds.Fits(ceiling: budgetPicoseconds);
    /// <summary>Spells a picosecond count in milliseconds, three places.</summary>
    /// <param name="picoseconds">The picoseconds.</param>
    /// <returns>The spelling, such as <c>4.213 ms</c>.</returns>
    public static string Milliseconds(long picoseconds) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{(picoseconds / 1e9):0.000} ms");
    /// <inheritdoc/>
    public override string ToString() => (m_picoseconds.IsKnown ? Milliseconds(picoseconds: m_picoseconds.Units) : m_picoseconds.ToString());

    public static RuleTime operator +(RuleTime left, RuleTime right) => new(picoseconds: (left.m_picoseconds + right.m_picoseconds));
}
