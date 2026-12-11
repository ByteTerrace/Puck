using System.Globalization;
using System.Text;

namespace Puck.State;

/// <summary>What a job set asks of a search: the bytes its jobs hold resident and the work units their upkeep spends
/// every tick, each summed from the jobs' plans.</summary>
/// <param name="ResidentBytes">Every job's <see cref="ArenaSearchPlan.ResidentBytes"/>, summed.</param>
/// <param name="UpkeepUnits">Every job's <see cref="SearchWork.Upkeep"/>, summed.</param>
public readonly record struct ArenaSearchPrice(long ResidentBytes, long UpkeepUnits);

public sealed partial class ArenaSearch {
    private ArenaSearchPrice m_price;

    /// <summary>Gets the installed job set's price, as admission summed it from the plans.</summary>
    public ArenaSearchPrice Price => m_price;
    /// <summary>Gets the bytes the installed jobs hold resident now, read from the arrays they allocated: their
    /// transposition tables, tree pools, per-token outputs and keys, ply records, seat vectors, scope cursors, the
    /// move-reach bitsets their walks have made so far, and their input-stamp rows. Object headers are not counted.</summary>
    /// <remarks>Safe to read from any thread: it reads array lengths, never their contents, from the job set installed
    /// when the read starts.</remarks>
    public long ResidentBytes {
        get {
            var total = 0L;

            foreach (var job in Volatile.Read(location: ref m_jobs)) {
                total += JobBytes(job: job);
            }

            return total;
        }
    }

    /// <summary>Prices a job set and decides whether a search admits it: the jobs' resident bytes together within
    /// <see cref="SearchCapacity.MaxResidentBytes"/> and their upkeep together within
    /// <see cref="SearchCapacity.MaxUpkeepUnitsPerTick"/>.</summary>
    /// <param name="plans">Every job's resolved plan, in section order.</param>
    /// <param name="price">The set's price, whether or not it is admitted.</param>
    /// <param name="reason">The refusal, naming the first job past a budget with its own price and the set's, or empty
    /// when admitted.</param>
    /// <returns><see langword="true"/> when the set fits both budgets.</returns>
    /// <remarks>A function of the plans alone, never of the arena's state or of which jobs have run, so a document is
    /// admitted or refused the same way on every machine and at every install. <see cref="Rebuild"/> asks it of every
    /// set it installs; a host that plans a document asks it too, to refuse the document before it runs.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="plans"/> is <see langword="null"/>.</exception>
    public static bool TryAdmit(IReadOnlyList<ArenaSearchPlan> plans, out ArenaSearchPrice price, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: plans);

        var bytes = 0L;
        var upkeep = 0L;
        var first = -1;

        for (var index = 0; (index < plans.Count); index++) {
            var plan = plans[index];

            bytes = Puck.Maths.BinaryIntegerFunctions.AddSaturating(left: bytes, right: plan.ResidentBytes);
            upkeep = Puck.Maths.BinaryIntegerFunctions.AddSaturating(left: upkeep, right: plan.Work.Upkeep);
            if (
                (first < 0) &&
                ((bytes > SearchCapacity.MaxResidentBytes) || (upkeep > SearchCapacity.MaxUpkeepUnitsPerTick))
            ) {
                first = index;
            }
        }

        price = new ArenaSearchPrice(ResidentBytes: bytes, UpkeepUnits: upkeep);
        if (first < 0) {
            reason = string.Empty;

            return true;
        }

        var crossing = plans[first];
        var text = new StringBuilder();

        text.Append(CultureInfo.InvariantCulture, $"search asks {bytes} bytes resident of the {SearchCapacity.MaxResidentBytes} it may hold and {upkeep} upkeep work units a tick of the {SearchCapacity.MaxUpkeepUnitsPerTick} it may spend, over {plans.Count} jobs; ");
        text.Append(CultureInfo.InvariantCulture, $"'{crossing.Name}' is the first past them, asking {crossing.ResidentBytes} bytes ({crossing.TranspositionEntries} transposition entries, {crossing.TreeNodes} tree nodes, {crossing.TokenCapacity} tokens over {crossing.CellCount} cells at depth {crossing.Depth}) and {crossing.Work.Upkeep} upkeep units");
        reason = text.ToString();

        return false;
    }

    // The job's per-token and per-seat state is sized from the arena's own rows, so a row holding more than the plan
    // declares would hold more than the plan's price; such a plan describes another document.
    private bool TryCheckCapacity(ArenaSearchPlan plan, out string reason) {
        var tokens = m_arena.CellCount(rowOrdinal: plan.TokensOrdinal);
        var seats = ((plan.ScoresOrdinal >= 0) ? m_arena.CellCount(rowOrdinal: plan.ScoresOrdinal) : 0);

        if (
            (tokens > plan.TokenCapacity) ||
            (seats > plan.SeatCapacity)
        ) {
            reason = $"search '{plan.Name}' is priced for {plan.TokenCapacity} tokens and {plan.SeatCapacity} seats, and the arena holds {tokens} and {seats}";

            return false;
        }

        reason = string.Empty;

        return true;
    }
    private static long JobBytes(Job job) {
        static long Of(Array? array, int element) => (((long)(array?.Length ?? 0)) * element);

        var total = (
            Of(array: job.Counts, element: sizeof(long)) + Of(array: job.Legal, element: sizeof(long)) + Of(array: job.Wide, element: sizeof(long)) +
            Of(array: job.Seats, element: sizeof(long)) +
            Of(array: job.ScopeMark, element: sizeof(int)) + Of(array: job.ScopeShape, element: sizeof(int)) +
            Of(array: job.ScopeTarget, element: sizeof(int)) + Of(array: job.ScopeToken, element: sizeof(int)) +
            Of(array: job.TokenKeys, element: CellKeyBytes) + Of(array: job.ChanceKeys, element: CellKeyBytes) +
            Of(array: job.ScoreKeys, element: CellKeyBytes) + Of(array: job.ReachKeys, element: CellKeyBytes) +
            Of(array: job.KeyRows, element: sizeof(int)) + Of(array: job.StampRows, element: sizeof(int)) +
            Of(array: job.StampVersions, element: sizeof(ulong)) +
            Of(array: job.TtKey, element: sizeof(ulong)) + Of(array: job.TtMeta, element: sizeof(long)) + Of(array: job.TtValue, element: sizeof(long)) +
            Of(array: job.Path, element: sizeof(int)) +
            Of(array: job.TreeChildCount, element: sizeof(int)) + Of(array: job.TreeFirstChild, element: sizeof(int)) +
            Of(array: job.TreeNextSibling, element: sizeof(int)) + Of(array: job.TreeParent, element: sizeof(int)) +
            Of(array: job.TreeScanStart, element: sizeof(int)) + Of(array: job.TreeScanned, element: sizeof(int)) +
            Of(array: job.TreeShape, element: sizeof(int)) + Of(array: job.TreeTarget, element: sizeof(int)) +
            Of(array: job.TreeToken, element: sizeof(int)) + Of(array: job.TreeTotal, element: sizeof(long)) +
            Of(array: job.TreeVisits, element: sizeof(long))
        );

        foreach (var level in job.Levels) {
            total += (ArenaSearchPlan.LevelBytes + Of(array: level.Seats, element: sizeof(long)));
        }

        total += ArenaSearchPlan.LevelBytes;
        if (job.Reach is { } reach) {
            total += Of(array: reach, element: sizeof(ulong));

            foreach (var each in reach) {
                if (each is not null) {
                    total += (Of(array: each.Occupied, element: sizeof(ulong)) + Of(array: each.Targets, element: sizeof(ulong)));
                }
            }
        }

        return total;
    }

    // A CellKey's size as the runtime lays it out, read rather than taken from the price's figure so a drift between
    // the two shows in the reading.
    private static readonly int CellKeyBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<CellKey>();
}
