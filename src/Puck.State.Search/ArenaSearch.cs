using Puck.Maths;

namespace Puck.State;

/// <summary>One job's progress as a read-back reads it.</summary>
/// <param name="Name">The job name.</param>
/// <param name="Running">Whether the job is still walking.</param>
/// <param name="Done">Whether the job has landed.</param>
/// <param name="Token">The token cursor.</param>
/// <param name="Tokens">How many tokens the job walks.</param>
/// <param name="Target">The candidate cursor.</param>
/// <param name="Cells">How many cells the job has.</param>
/// <param name="Count">How many candidates the root accepted.</param>
/// <param name="Nodes">How many candidates the job has judged.</param>
/// <param name="NodesPerStep">The most candidates one step judges.</param>
/// <param name="JudgeCost">The work units one judge run costs.</param>
/// <param name="Allowance">The work units one step may spend on the job.</param>
/// <param name="PeakStepWork">The most work units any one step has spent on the job since it last restarted.</param>
/// <param name="Work">The work units the job has spent since it last restarted.</param>
/// <param name="HasScore">Whether the job compares plies by a score.</param>
/// <param name="Depth">The authored depth cap.</param>
/// <param name="PassDepth">The depth the current iterative-deepening pass searches to.</param>
/// <param name="BestScore">The best score the deepest completed pass found.</param>
/// <param name="BestToken">The token of the best candidate, or <c>-1</c>.</param>
/// <param name="BestTarget">The target of the best candidate, or <c>-1</c>.</param>
/// <param name="Iteration">How many tree iterations have run.</param>
/// <param name="Iterations">How many tree iterations the job runs.</param>
/// <param name="JudgeRules">How many rules a verdict evaluates.</param>
/// <param name="HasOutcome">Whether the job's method backpropagates an outcome rather than a score.</param>
/// <param name="TreeNodes">How many nodes of its pool a tree job's tree holds, the root included; zero for a job that
/// grows no tree.</param>
/// <param name="Faults">How many steps a judge rule or score faulted in, each rewound and landing nothing, since the
/// job was installed or restored.</param>
/// <param name="Restarts">How many times the job has discarded its progress since it was installed or restored.</param>
/// <param name="LastRestart">Why the job last discarded its progress.</param>
/// <param name="LastRestartRow">The input row whose change caused the last restart, when <paramref name="LastRestart"/>
/// is <see cref="ArenaSearchRestart.Inputs"/> and a row's version moved; otherwise empty.</param>
/// <param name="ResidentBytes">The bytes the job's plan prices it at holding resident
/// (<see cref="ArenaSearchPlan.ResidentBytes"/>).</param>
/// <param name="Upkeep">The work units the job's plan prices its per-tick upkeep at (<see cref="SearchWork.Upkeep"/>).</param>
public readonly record struct ArenaSearchStatus(
    string Name, bool Running, bool Done, int Token, int Tokens, int Target, int Cells, long Count, long Nodes, int NodesPerStep, long JudgeCost,
    long Allowance, long PeakStepWork, long Work,
    bool HasScore, int Depth, int PassDepth, long BestScore, int BestToken, int BestTarget, int Iteration, int Iterations,
    int JudgeRules = 0, bool HasOutcome = false, int TreeNodes = 0, long Faults = 0,
    long Restarts = 0, ArenaSearchRestart LastRestart = ArenaSearchRestart.None, string LastRestartRow = "",
    long ResidentBytes = 0, long Upkeep = 0
);
/// <summary>Why a search job discarded its progress.</summary>
public enum ArenaSearchRestart : byte {
    /// <summary>The job has not restarted.</summary>
    None,
    /// <summary>The job started a walk it had no progress toward: it was installed, or a disclosure refusal lifted.</summary>
    Started,
    /// <summary>A row the job reads changed.</summary>
    Inputs,
    /// <summary>The tick pair moved under a job that reads it.</summary>
    Clock,
    /// <summary>The arena's byte total or key ledger left the room the walk's mints and reservations were admitted
    /// under.</summary>
    Headroom,
    /// <summary>A suspended descent could not be reopened from its recorded candidates.</summary>
    Replay,
    /// <summary>A judge rule or score faulted.</summary>
    Fault,
    /// <summary>A judge, a score or the arena threw out of the step.</summary>
    Thrown,
}
/// <summary>
/// Runs a set of search jobs over one <see cref="StateArena"/>: each candidate is a journal scope holding the
/// candidate's own writes and whatever the supplied <see cref="IArenaSearchJudge"/> writes on top of them, and each
/// ply of the search is one more scope open on the same arena. A job restarts whenever the arena's input rows
/// change and lands its answer as a set of <see cref="ArenaSearchWrite"/>s once the walk completes.
/// </summary>
/// <remarks>
/// <para>Every scope the search opens is rewound before <see cref="Step"/> returns, so the arena a caller reads
/// between steps is byte-for-byte what it was before the step; a suspended descent is replayed from its recorded
/// candidates at the start of the next step. That holds when a judge, a score, or the arena throws out of a step
/// too: the scopes the step had open are rewound before the exception leaves, and the job it interrupted restarts
/// on the next step, since its cursors stopped partway through a candidate. A landing that throws is different:
/// the walk is finished and its answer is whole, so the job stays unlanded and the next step hands the same answer
/// to the door again, unless the inputs moved and restarted it first.</para>
/// <para>A job's verdict and score come from its own <see cref="IArenaSearchJudge"/> over a reader-shaped view of
/// the scoped arena, so the search carries no document or wire concept: a caller resolves its own plans, supplies
/// its own judge, and translates a landed job's writes into whatever mutation vocabulary it owns.</para>
/// </remarks>
public sealed partial class ArenaSearch {
    // One ply of the walk: the root, a move ply, or a chance ply. A chance ply enumerates outcomes through its
    // candidate cursor and folds a weighted sum instead of a maximum; the rest of its window goes unused.
    private sealed class Level {
        public long Alpha = -SearchCapacity.TerminalScoreBound;

        public long AlphaEntry;
        public long BaseTurn;

        public long Best = -SearchCapacity.TerminalScoreBound;
        public int BestTarget = -1;
        public int BestToken = -1;
        public long Beta = SearchCapacity.TerminalScoreBound;

        // The outcomes folded so far, each value times its weight, and the weight they carried. The sum is exact:
        // a baked table's whole weight fits one word, so values of TerminalScoreBound magnitude under it stay inside 128 bits
        // however many outcomes share it.
        public Int128 ChanceSum;
        public ulong ChanceWeight;

        // The cell the candidate that opened this ply lands on, which is what the parent folds as its best move.
        public int EntryTarget = -1;

        // The position's key and the window's lower edge at entry, for the transposition table's store.
        public ulong Key;

        // The seat vector of the best line found at this ply. A scope rewind discards what the position carried, so
        // a max-n fold remembers the vector here instead of in the position it came from.
        public long[] Seats = [];

        public int Shape;
        public int Target;
        public int Token;
    }
    private sealed class Job {
        // Whether a judge rule or score faulted since the step began: the step then decides nothing and restarts.
        public bool StepFaulted;

        // Every array is sized by the plan member its price reads (ArenaSearchPlan.ResidentBytes), and the token and
        // seat counts are the arena's, which Rebuild holds within the plan's declared capacities.
        public Job(ArenaSearchPlan plan, int tokenCapacity, int cellCount, int seatCount) {
            var scopes = plan.ScopeCapacity;

            Counts = new long[tokenCapacity];
            Legal = new long[tokenCapacity];
            Levels = BuildLevels(
                depth: plan.Depth,
                seatCount: seatCount
            );
            Seats = new long[seatCount];
            Plan = plan;
            ScopeMark = new int[scopes];
            ScopeShape = new int[scopes];
            ScopeTarget = new int[scopes];
            ScopeToken = new int[scopes];
            Reach = plan.Shapes.Any(static shape => shape.Moves is not null) ? new MoveReach?[scopes + 1] : null;
            TokenKeys = new CellKey[tokenCapacity];
            Wide = ((plan.ReachOrdinal >= 0)
                ? new long[(tokenCapacity * WideWordsPerToken(cellCount: cellCount))]
                : null
            );

            if (plan.TranspositionEntries is > 0 and var entries) {
                TtKey = new ulong[entries];
                TtMeta = new long[entries];
                TtValue = new long[entries];
            }
            if (plan.TreeNodes is > 0 and var nodes) {
                Path = new int[(plan.Depth + 2)];
                TreeChildCount = new int[nodes];
                TreeFirstChild = new int[nodes];
                TreeNextSibling = new int[nodes];
                TreeParent = new int[nodes];
                TreeScanStart = new int[nodes];
                TreeScanned = new int[nodes];
                TreeShape = new int[nodes];
                TreeTarget = new int[nodes];
                TreeToken = new int[nodes];
                TreeTotal = new long[nodes];
                TreeVisits = new long[nodes];
            }
        }

        public int Active { get; set; }

        // Steps that faulted and landed nothing; a diagnostic, never part of the job's answer.
        public long Faults;
        public bool DisclosureRefused;
        public int[] OutputRows = [];

        public long Alpha { get => Root.Alpha; set => Root.Alpha = value; }
        public long BaseTurn { get => Root.BaseTurn; set => Root.BaseTurn = value; }
        public long Best { get => Root.Best; set => Root.Best = value; }
        public int BestTarget { get => Root.BestTarget; set => Root.BestTarget = value; }
        public int BestToken { get => Root.BestToken; set => Root.BestToken = value; }
        public long Beta { get => Root.Beta; set => Root.Beta = value; }
        // How many of the open scopes hold a chance draw rather than a move, so a ply counts moves alone.
        public int ChanceScopes { get; set; }

        public CellKey[] ChanceKeys { get; set; } = [];

        public long Count { get; set; }
        public long[] Counts { get; set; }
        public bool Done { get; set; }
        public int Iteration { get; set; }

        public IArenaSearchJudge Judge { get; set; } = null!;
        public readonly MoveReach?[]? Reach;
        public bool PreparedReach;
        // Every row a position key folds: what the plan names and what the judge reads, ascending.
        public int[] KeyRows { get; set; } = [];
        // The rows the job's input stamp folds: its key rows and the held and revision slots its outputs are taken
        // against, less every job's outputs, ascending. A row outside them cannot change what the job lands, so a
        // write to one never restarts it.
        public int[] StampRows { get; set; } = [];
        // The version each stamp row stood at when the stamp was last folded. A version is the arena's own and never
        // checkpointed, so it only says the fold may be reused; the stamp a job compares stays the fold of the rows'
        // content, which a restored arena reproduces.
        public ulong[] StampVersions { get; set; } = [];

        public bool StampFolded { get; set; }
        public ulong StampValue { get; set; }
        // The first stamp row whose version moved at the last fold that moved one, or -1; a diagnostic.
        public int StampMovedRow { get; set; } = -1;
        // The stamp of the job's rows alone, without the tick pair, at this step and at the last restart; diagnostics
        // that tell an input change from a clock one.
        public ulong StepState { get; set; }
        public ulong RestartState { get; set; }
        // What the walk since the last restart asked of the arena's shared ceilings. It is simulation state: whether a
        // later step restarts the walk depends on it.
        public ArenaSearchHeadroom Headroom { get; set; }
        // How often and why the job discarded its progress; diagnostics, never part of the job's answer.
        public long Restarts;
        public ArenaSearchRestart LastRestart;
        public int LastRestartRow = -1;
        // The judge reads the live clock directly, or one of its keyed rows has value-over-time traits. This is
        // derived once when the job is installed, keeping an idle untimed step to its existing row-version walk.
        public bool TimeSensitive { get; set; }
        public long[] Legal { get; set; }
        public Level[] Levels { get; set; }
        public long Nodes { get; set; }
        public int[]? Path { get; set; }
        public int PathLength { get; set; }
        public int Phase { get; set; }
        public ArenaSearchPlan Plan { get; set; }
        public int PlayCount { get; set; }
        public int PlayoutPlies { get; set; }

        // Ply zero. Iterative-deepening negamax is engaged only for a scored job; the root folds candidates into
        // its window but never cuts on it, so the root outputs never depend on whether a score is authored.
        public Level Root { get; } = new();
        public CellKey[] ScoreKeys { get; set; } = [];

        // The seat vector read off the arena, reused by every max-n fold.
        public long[] Seats { get; set; }
        // The open journal scopes, innermost last, beside the candidate each one applied: a step's suspension
        // rewinds them all and the next step replays them from these cursors, so no position is ever copied.
        public int[] ScopeMark { get; set; }
        public bool Running { get; set; }
        public int ScopeCount { get; set; }
        public int[] ScopeShape { get; set; }
        public int[] ScopeTarget { get; set; }
        public int[] ScopeToken { get; set; }
        public int Shape { get => Root.Shape; set => Root.Shape = value; }
        public ulong Stamp { get; set; }
        // The most any one step has spent on the job, and what the job has spent in all, since it restarted.
        public long PeakStepWork { get; set; }
        public int Target { get => Root.Target; set => Root.Target = value; }
        public int Token { get => Root.Token; set => Root.Token = value; }
        public int TokenCount { get; set; }
        public CellKey[] TokenKeys { get; set; }
        public int[]? TreeChildCount { get; set; }
        public int TreeCount { get; set; }
        // A node's children are a list: the eldest is FirstChild and each names the next in NextSibling, -1 ending it.
        public int[]? TreeFirstChild { get; set; }
        public int[]? TreeNextSibling { get; set; }
        public int[]? TreeParent { get; set; }
        // How many of its candidates a node's own expansion has scanned, and the flat candidate it scans from.
        public int[]? TreeScanStart { get; set; }
        public int[]? TreeScanned { get; set; }
        public int[]? TreeShape { get; set; }
        public int[]? TreeTarget { get; set; }
        public int[]? TreeToken { get; set; }
        public long[]? TreeTotal { get; set; }
        public long[]? TreeVisits { get; set; }
        // A position's value, and its meta word (TranspositionGenerationShift): the plies it covers, its bound flag and the
        // generation of the walk that stored it. An entry is live only while its generation is TtGeneration, so a
        // restart discards the whole table by moving the generation (RestartTransposition).
        public ulong[]? TtKey { get; set; }
        public bool TreeActive { get; set; }
        public long TtGeneration { get; set; } = 1L;
        public long[]? TtMeta { get; set; }
        public long[]? TtValue { get; set; }
        // The playout ply's scan: how many candidates it has tried, and the flat candidate it tries from.
        public int UScan { get; set; }
        public int UStart { get; set; }

        public CellKey[] ReachKeys { get; set; } = [];

        public long[]? Wide { get; set; }
        public long Work { get; set; }
        // The job's index among the installed jobs, which selects its draw stream.
        public int Ordinal { get; init; }

        public Pcg32XshRr Stream;

        // PassDepth is the depth the current pass searches to; Active is which ply (0 = root) is being expanded.
        public int PassDepth { get; set; } = 1;

        public static Level[] BuildLevels(int depth, int seatCount) {
            var levels = new Level[Math.Max(
                val1: 0,
                val2: (depth - 1)
            )];

            for (var index = 0; (index < levels.Length); index++) {
                levels[index] = new Level { Seats = new long[seatCount] };
            }

            return levels;
        }
    }

    private readonly StateArena m_arena;
    private readonly Action<string, string>? m_narrate;
    private readonly List<ArenaSearchWrite> m_outputs = [];

    private Job[] m_jobs = [];
    // Each job's input stamp this step and whether its walk must restart, so choosing the job a step advances
    // allocates nothing.
    private ulong[] m_stepStamps = [];
    private bool[] m_stepMoved = [];
    // What the walking job asks of the arena's shared ceilings; registered on the arena only while a walk runs, and
    // clear outside one.
    private readonly ArenaHeadroomWatch m_headroom = new();
    private CellKey m_bestRevisionKey;
    private CellKey m_bestScoreKey;
    private CellKey m_bestTargetKey;
    private CellKey m_bestTokenKey;
    private CellKey m_slotKey;
    private ulong m_engineTick;
    private ulong m_tick;

    /// <summary>Initializes the search over one arena.</summary>
    /// <param name="arena">The arena every candidate scope opens on.</param>
    /// <param name="narrate">Delivers one narration line (channel, text), or <see langword="null"/> to leave a
    /// job's refused landing undelivered.</param>
    /// <exception cref="ArgumentNullException"><paramref name="arena"/> is <see langword="null"/>.</exception>
    public ArenaSearch(StateArena arena, Action<string, string>? narrate = null) {
        ArgumentNullException.ThrowIfNull(argument: arena);
        m_arena = arena;
        m_narrate = narrate;

        ResolveArenaKeys();
    }

    // The keys a landed job addresses its own output rows by. Relayout replaces the arena's runtime key table,
    // so they are re-resolved on every install rather than held from construction.
    private void ResolveArenaKeys() {
        var keys = m_arena.Keys;

        _ = keys.TryResolve(key: out m_bestRevisionKey, name: CellName.Parse(candidate: "revision"));

        _ = keys.TryResolve(
            key: out m_bestScoreKey,
            name: CellName.Parse(candidate: "score")
        );
        _ = keys.TryResolve(
            key: out m_bestTargetKey,
            name: CellName.Parse(candidate: "to")
        );
        _ = keys.TryResolve(
            key: out m_bestTokenKey,
            name: CellName.Parse(candidate: "token")
        );
        _ = keys.TryResolve(
            key: out m_slotKey,
            name: StateRow.SlotKey
        );
    }

    /// <summary>Gets the arena every candidate scope opens on.</summary>
    public StateArena Arena => m_arena;
    /// <summary>Gets how many jobs are installed.</summary>
    public int Count => m_jobs.Length;

    /// <summary>Installs a job set, restarting every job on its next step.</summary>
    /// <param name="plans">Every job's resolved plan, in section order.</param>
    /// <param name="judges">Each plan's judge, parallel to <paramref name="plans"/>.</param>
    /// <param name="reason">Why the job set was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the job set's price fits the search's budgets (<see cref="TryAdmit"/>),
    /// every plan addresses rows this arena carries within its declared capacities, and every judge is admitted to its
    /// plan.</returns>
    /// <remarks>This is the one door a job set is installed through, and admission is asked once here and never
    /// again: a set past the resident or upkeep budget is refused by its price, and a plan whose rules need a facet the
    /// judge's host does not serve is refused by name, before any candidate is judged. A refusal leaves the installed
    /// set untouched.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="plans"/> or <paramref name="judges"/> is
    /// <see langword="null"/>.</exception>
    public bool Rebuild(ArenaSearchPlan[] plans, IArenaSearchJudge[] judges, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: judges);
        ArgumentNullException.ThrowIfNull(argument: plans);

        if (judges.Length != plans.Length) {
            reason = $"the search was handed {judges.Length} judges for {plans.Length} plans";

            return false;
        }

        if (!TryAdmit(
            plans: plans,
            price: out var price,
            reason: out reason
        )) {
            return false;
        }

        ResolveArenaKeys();

        var jobs = new Job[plans.Length];
        var rows = m_arena.Layout.RowCount;

        for (var index = 0; (index < plans.Length); index++) {
            var plan = plans[index];
            var judge = judges[index];

            if (judge is null) {
                reason = $"search '{plan.Name}' was handed no judge";

                return false;
            }
            if (!TryCheckRows(
                plan: plan,
                reason: out reason,
                rows: rows
            ) || !TryCheckCapacity(
                plan: plan,
                reason: out reason
            )) {
                return false;
            }
            if (!ReferenceEquals(
                objA: judge.Arena,
                objB: m_arena
            )) {
                reason = $"search '{plan.Name}' was handed a judge over another arena";

                return false;
            }
            if (
                plan.Scored &&
                !judge.Scores
            ) {
                reason = $"search '{plan.Name}' is scored but its judge reads no score";

                return false;
            }
            if (
                (plan.BestOrdinal >= 0) &&
                (!m_bestScoreKey.IsValid || !m_bestTargetKey.IsValid || !m_bestTokenKey.IsValid || ((plan.RevisionOrdinal >= 0) && !m_bestRevisionKey.IsValid))
            ) {
                reason = $"search '{plan.Name}' writes a best-move row, and this catalog interns no 'token', 'to', and 'score' keys to address it by";

                return false;
            }
            if (!judge.TryAdmit(
                plan: plan,
                refusal: out reason
            )) {
                return false;
            }
            if (!TryCheckWork(
                plan: plan,
                reason: out reason
            )) {
                return false;
            }

            var job = new Job(
                cellCount: plan.CellCount,
                plan: plan,
                seatCount: ((plan.ScoresOrdinal >= 0)
                    ? m_arena.CellCount(rowOrdinal: plan.ScoresOrdinal)
                    : 0),
                tokenCapacity: m_arena.CellCount(rowOrdinal: plan.TokensOrdinal)
            ) {
                Judge = judge,
                OutputRows = plan.Outputs(),
                Ordinal = index,
                ReachKeys = ResolveReachKeys(plan: plan),
            };

            job.ChanceKeys = ResolveRowKeys(
                count: (plan.Chance?.CellCount ?? 0),
                rowOrdinal: (plan.Chance?.RowOrdinal ?? -1)
            );
            job.KeyRows = ResolveKeyRows(
                judge: judge,
                plan: plan
            );
            job.TimeSensitive = judge.ReadsTick;

            foreach (var ordinal in job.KeyRows) {
                job.TimeSensitive |= m_arena.Layout[ordinal].VariesWithTime;
            }
            job.ScoreKeys = ResolveRowKeys(
                count: job.Seats.Length,
                rowOrdinal: plan.ScoresOrdinal
            );
            jobs[index] = job;
        }

        m_jobs = jobs;
        m_price = price;
        m_stepStamps = new ulong[jobs.Length];
        m_stepMoved = new bool[jobs.Length];

        foreach (var job in jobs) {
            job.StampRows = ResolveStampRows(job: job);
            job.StampVersions = new ulong[job.StampRows.Length];
        }

        reason = string.Empty;

        return true;
    }
    /// <summary>Advances one job with work to do by what its allowance and its judged-candidate quota admit, landing a
    /// finished job's outputs through <paramref name="apply"/>.</summary>
    /// <remarks>A job has work to do while it is enabled and its inputs moved, its walk is open, or its answer has not
    /// landed. Each allowance is the whole tick's search share, so a tick steps one such job: the
    /// <c>tick mod n</c>-th of the <c>n</c> that have work, in installed order. A job alone with work steps every
    /// tick, and several take turns.</remarks>
    /// <param name="tick">The simulation tick.</param>
    /// <param name="engineTick">The engine tick a value-over-time read answers as of.</param>
    /// <param name="apply">Installs one job's writes through the caller's own door.</param>
    /// <returns><see langword="true"/> when an output installed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="apply"/> is <see langword="null"/>.</exception>
    [Replaces(root: typeof(StateArena))]
    public bool Step(ulong tick, ulong engineTick, Func<IReadOnlyList<ArenaSearchWrite>, bool> apply) {
        ArgumentNullException.ThrowIfNull(argument: apply);
        m_engineTick = engineTick;
        m_tick = tick;

        if (m_jobs.Length == 0) {
            return false;
        }

        var stamps = m_stepStamps;
        var moved = m_stepMoved;
        var busy = 0;

        for (var index = 0; (index < m_jobs.Length); index++) {
            var job = m_jobs[index];

            if (!AdmitsAudience(job) || (job.Plan.EnabledOrdinal >= 0) && (Slot(rowOrdinal: job.Plan.EnabledOrdinal) == 0L)) {
                continue;
            }
            job.StepState = InputStamp(job: job);
            stamps[index] = Stamp(
                job: job,
                stateStamp: job.StepState
            );
            moved[index] = ((job.Stamp != stamps[index]) || !HeadroomStands(job: job));
            if (moved[index] || job.Running || !job.Done) {
                busy++;
            }
        }
        if (busy == 0) {
            return false;
        }

        var turn = ((int)(tick % ((ulong)busy)));

        for (var index = 0; (index < m_jobs.Length); index++) {
            var job = m_jobs[index];

            if (
                job.DisclosureRefused || ((job.Plan.EnabledOrdinal >= 0) && (Slot(rowOrdinal: job.Plan.EnabledOrdinal) == 0L)) ||
                (!moved[index] && !job.Running && job.Done)
            ) {
                continue;
            }
            if (turn-- == 0) {
                return StepJob(
                    apply: apply,
                    job: job,
                    jobStamp: stamps[index],
                    moved: moved[index]
                );
            }
        }

        return false;
    }

    private bool StepJob(Job job, ulong jobStamp, bool moved, Func<IReadOnlyList<ArenaSearchWrite>, bool> apply) {
        var work = job.Plan.Work;
        var spent = 0L;

        // A restart and a replay are work the step does before the walk moves, so both come out of the step's
        // allowance; SearchWork.Minimum is what leaves a unit after the costliest pair.
        if (moved || (!job.Running && !job.Done)) {
            Restart(
                cause: RestartCause(job: job, stamp: jobStamp),
                job: job,
                stamp: jobStamp
            );
            spent += work.Restart;
        }
        if (job.Running) {
            // A judge rule or score that faults anywhere in the step decides nothing: the step rewinds and restarts as
            // a thrown one does, and lands nothing, so the job's last answer stands.
            job.StepFaulted = false;
            m_arena.WatchHeadroom(watch: m_headroom);

            try {
                spent += work.Replay(scopes: job.ScopeCount);
                if (!Replay(job: job)) {
                    Restart(
                        cause: ArenaSearchRestart.Replay,
                        job: job,
                        stamp: jobStamp
                    );
                    spent += work.Restart;
                }

                spent = Walk(
                    job: job,
                    spent: spent
                );
            } catch {
                // Rewinding first puts the arena back to what the stamp was taken over, so the restart reads
                // the position the step started from.
                Suspend(job: job);
                Restart(
                    cause: ArenaSearchRestart.Thrown,
                    job: job,
                    stamp: jobStamp
                );

                throw;
            } finally {
                m_arena.WatchHeadroom(watch: null);
            }

            Suspend(job: job);
            if (job.StepFaulted) {
                Restart(
                    cause: ArenaSearchRestart.Fault,
                    job: job,
                    stamp: jobStamp
                );
                job.Faults++;
            }

            NoteHeadroom(job: job);
        }

        job.PeakStepWork = Math.Max(
            val1: job.PeakStepWork,
            val2: spent
        );
        job.Work += spent;
        if (
            job.Running ||
            job.Done
        ) {
            return false;
        }

        // Done is set only once the door has answered, so a door that throws leaves the job to land again.
        var installed = Land(
            apply: apply,
            job: job
        );

        job.Done = true;

        return installed;
    }

    /// <summary>Returns the transposition key of the position the arena holds for one job.</summary>
    /// <param name="index">The job's index in the installed set.</param>
    /// <returns>The key.</returns>
    /// <remarks>The root key folds the rows the job's plan addresses and the rows its judge reads, so a row outside
    /// both moves the arena's own hash and never this. A transposition key also folds the move ply supplied to a
    /// judge, because a search-only rule may read it.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> addresses no installed job.</exception>
    public ulong PositionKey(int index) => PositionKey(
        job: JobAt(index: index),
        movePly: 0
    );
    /// <summary>Returns one job's progress.</summary>
    /// <param name="index">The job's index in the installed set.</param>
    /// <returns>The status.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> addresses no installed job.</exception>
    public ArenaSearchStatus Status(int index) {
        var job = JobAt(index: index);
        var plan = job.Plan;

        return new ArenaSearchStatus(
            Name: plan.Name,
            Running: job.Running,
            Done: job.Done,
            Token: job.Token,
            Tokens: job.TokenCount,
            Target: job.Target,
            Cells: plan.CellCount,
            Count: job.Count,
            Nodes: job.Nodes,
            NodesPerStep: plan.Nodes,
            JudgeCost: plan.Work.Judge,
            Allowance: plan.Work.Allowance,
            PeakStepWork: job.PeakStepWork,
            Work: job.Work,
            HasScore: (plan.Scored || (plan.ScoresOrdinal >= 0)),
            Depth: plan.Depth,
            PassDepth: job.PassDepth,
            BestScore: job.Best,
            BestToken: job.BestToken,
            BestTarget: job.BestTarget,
            Iteration: job.Iteration,
            Iterations: plan.Iterations,
            JudgeRules: job.Judge.RuleCount,
            HasOutcome: (plan.Method == SearchMethod.MonteCarlo),
            TreeNodes: job.TreeCount,
            Faults: job.Faults,
            Restarts: job.Restarts,
            LastRestart: job.LastRestart,
            LastRestartRow: ((((uint)job.LastRestartRow) < ((uint)m_arena.Catalog.Descriptors.Count)) ? m_arena.Catalog.Descriptors[job.LastRestartRow].Name : string.Empty),
            ResidentBytes: plan.ResidentBytes,
            Upkeep: plan.Work.Upkeep
        );
    }

    private Job JobAt(int index) => ((((uint)index) < ((uint)m_jobs.Length))
        ? m_jobs[index]
        : throw new ArgumentOutOfRangeException(
            actualValue: index,
            message: "The search carries no job at that index.",
            paramName: nameof(index)
        )
    );
    private static int WideWordsPerToken(int cellCount) => cellCount.CeilingDivide(divisor: 64);
    private static bool WideBit(long[] wide, int token, int cell, int words) {
        var index = ((token * words) + (cell >> 6));

        return (
            (((uint)index) < ((uint)wide.Length)) &&
            ((wide[index] & (1L << (cell & 63))) != 0L)
        );
    }
    private static void SetWideBit(long[] wide, int token, int cell, int words) {
        var index = ((token * words) + (cell >> 6));

        if (((uint)index) < ((uint)wide.Length)) {
            wide[index] |= (1L << (cell & 63));
        }
    }
    private static bool TryCheckRows(ArenaSearchPlan plan, int rows, out string reason) {
        Span<int> required = [
            plan.TokensOrdinal,
            plan.TurnOrdinal,
            plan.VerdictOrdinal,
            ((plan.EnabledOrdinal >= 0) ? plan.EnabledOrdinal : plan.TurnOrdinal),
            ((plan.RevisionOrdinal >= 0) ? plan.RevisionOrdinal : plan.TurnOrdinal),
            ((plan.ScoresOrdinal >= 0)
                ? plan.ScoresOrdinal
                : plan.TurnOrdinal),
            ((plan.Chance is { } chance)
                ? chance.RowOrdinal
                : plan.TurnOrdinal),
        ];

        foreach (var ordinal in required) {
            if (((uint)ordinal) >= ((uint)rows)) {
                reason = $"search '{plan.Name}' addresses row ordinal {ordinal}, which this arena does not carry";

                return false;
            }
        }

        foreach (var ordinal in plan.ZoneOrdinals) {
            if (((uint)ordinal) >= ((uint)rows)) {
                reason = $"search '{plan.Name}' addresses zone row ordinal {ordinal}, which this arena does not carry";

                return false;
            }
        }

        return TryCheckChance(
            plan: plan,
            reason: out reason
        );
    }
    // A chance node's table holds one run of cell values per weight, and the weights sum inside the word the
    // expectation divides by: a table of any other shape would be indexed past its end, and a sum that wrapped would
    // average against the wrong total.
    private static bool TryCheckChance(ArenaSearchPlan plan, out string reason) {
        reason = string.Empty;

        if (plan.Chance is not { } node) {
            return true;
        }
        if (
            (node.Weights is not { Length: > 0 } weights) ||
            (node.Outcomes is not { } outcomes) ||
            (node.CellCount < 1) ||
            (((long)outcomes.Length) != (((long)weights.Length) * node.CellCount))
        ) {
            reason = $"search '{plan.Name}' declares a chance node whose outcome table does not hold {node.CellCount} cell value(s) for each of its {(node.Weights?.Length ?? 0)} weight(s)";

            return false;
        }

        if (
            (node.AtDepth < 0) ||
            (node.AtDepth >= plan.Depth)
        ) {
            reason = $"search '{plan.Name}' declares a chance node at ply {node.AtDepth}, outside the {plan.Depth} it searches";

            return false;
        }
        if (plan.ScoresOrdinal >= 0) {
            reason = $"search '{plan.Name}' declares a chance node, which averages one value, over per-seat scores, which fold a vector";

            return false;
        }

        var total = 0UL;

        foreach (var weight in weights) {
            if (weight > (ulong.MaxValue - total)) {
                reason = $"search '{plan.Name}' declares a chance node whose weights sum past what one word holds";

                return false;
            }

            total += weight;
        }

        return true;
    }
    // A job whose allowance cannot cover a restart, a full replay, and one unit would stop making progress the
    // first step its scopes ran that deep, so it is refused with the sum it needs rather than left to starve.
    private static bool TryCheckWork(ArenaSearchPlan plan, out string reason) {
        var work = plan.Work;

        if (plan.Nodes < 1) {
            reason = $"search '{plan.Name}' judges {plan.Nodes} candidates a step, and a job that judges none never lands";

            return false;
        }
        if (
            (work.Minimum == long.MaxValue) ||
            (work.Allowance < work.Minimum)
        ) {
            reason = $"search '{plan.Name}' may spend {work.Allowance} work units a step and needs {((work.Minimum == long.MaxValue)
                ? "more than any allowance holds"
                : work.Minimum.ToString(provider: System.Globalization.CultureInfo.InvariantCulture))} to make progress: a restart at {work.Restart}, a replay of {work.Scopes} scopes at {work.Candidate} each, and one unit at {work.Unit}";

            return false;
        }

        reason = string.Empty;

        return true;
    }
    private CellKey[] ResolveReachKeys(ArenaSearchPlan plan) {
        if (
            (plan.ReachOrdinal < 0) ||
            (plan.Topology is not { } topology)
        ) {
            return [];
        }

        var keys = new CellKey[topology.CellCount];

        // A reach board is an output: its cells are painted, never authored, so the catalog has no key for one
        // until the job lands it. Interning here, in the topology's own cell order, is what gives a landed write an
        // address at all.
        for (var cell = 0; (cell < keys.Length); cell++) {
            keys[cell] = m_arena.Catalog.Keys.Intern(name: topology.NameOf(cell: cell));
        }

        return keys;
    }
    // One key per cell position of a row, for a table a walk addresses by position rather than by name.
    private CellKey[] ResolveRowKeys(int rowOrdinal, int count) {
        if (
            (rowOrdinal < 0) ||
            (count <= 0)
        ) {
            return [];
        }

        var keys = new CellKey[count];

        for (var position = 0; (position < count); position++) {
            if (!m_arena.TryKeyAt(
                key: out keys[position],
                position: position,
                rowOrdinal: rowOrdinal
            )) {
                keys[position] = default;
            }
        }

        return keys;
    }
    // The rows a position key folds: what the plan itself addresses, plus what the judge's own rules and score
    // read. A row outside this set cannot change a candidate's verdict, so two positions differing only there are
    // the same position to the job.
    private static int[] ResolveKeyRows(ArenaSearchPlan plan, IArenaSearchJudge judge) => plan.Dependencies(judge.KeyRows);

    private bool AdmitsAudience(Job job) {
        foreach (var target in job.OutputRows) {
            foreach (var source in job.KeyRows) {
                if (m_arena.ReadAudienceEncloses(source, m_arena.Rows[target].Visibility)) { continue; }
                if (!job.DisclosureRefused) {
                    Suspend(job);
                    job.Running = false;
                    job.Done = false;
                    job.Stamp = 0;
                    job.Faults++;
                    m_narrate?.Invoke("state.search", $"[state.search: SearchWidensAudience: '{job.Plan.Name}' reads '{m_arena.Rows[source].Name}' beyond the audience of '{m_arena.Rows[target].Name}']");
                }
                job.DisclosureRefused = true;
                return false;
            }
        }
        if (job.DisclosureRefused) { job.Stamp = 0; job.DisclosureRefused = false; }
        return true;
    }
    // The arena's retained key ledger, byte total and layout: everything a check against the shared ceilings reads.
    private ulong LedgerFold() {
        var ledger = ProbeHash.Create();

        m_arena.AddKeyLedgerTo(hash: ref ledger);
        ledger.Add(value: m_arena.Bytes);
        ledger.Add(value: m_arena.Layout.Bytes);

        return ledger.Value;
    }
    // Whether the arena still admits whatever the job's walk since its last restart was admitted, refused as it was
    // refused. The ledger and byte total are shared by every row, so they reach a job's answer only through a mint,
    // a reservation or a visibility the walk made, each of which the watch saw: a walk that made none stands whatever
    // they become; one whose checks all admitted stands while the committed totals stay inside the room the tightest
    // check left, over the same layout; one a check refused stands only while all three stand exactly.
    private bool HeadroomStands(Job job) {
        var headroom = job.Headroom;

        if (!headroom.Consulted) {
            return true;
        }
        if (headroom.Refused) {
            return (headroom.Ledger == LedgerFold());
        }

        return (
            (m_arena.Bytes <= headroom.ByteCeiling) &&
            (m_arena.Keys.Count <= headroom.KeyCeiling) &&
            (m_arena.Layout.Bytes == headroom.LayoutBytes)
        );
    }
    // Takes what this step's walk asked of the shared ceilings into the job's headroom, read after the walk's scopes
    // rewound so the totals are the ones every check was made over, less the walk's own mints and growth. A check that
    // left `room` would admit again while the committed totals grow by at most that much.
    private void NoteHeadroom(Job job) {
        if (!m_headroom.Consulted) {
            return;
        }

        var held = job.Headroom;
        var bytes = (m_arena.Bytes + m_headroom.ByteRoom);
        var keys = (m_arena.Keys.Count + m_headroom.KeyRoom);

        job.Headroom = new ArenaSearchHeadroom(
            ByteCeiling: (held.Consulted ? Math.Min(val1: held.ByteCeiling, val2: bytes) : bytes),
            Consulted: true,
            KeyCeiling: (held.Consulted ? Math.Min(val1: held.KeyCeiling, val2: keys) : keys),
            LayoutBytes: m_arena.Layout.Bytes,
            Ledger: LedgerFold(),
            Refused: (held.Refused || m_headroom.Refused)
        );
        m_headroom.Clear();
    }
    // One job's input rows folded in ordinal order. A row whose version has not moved holds the bytes it held, so the
    // fold is taken again only when one of the job's rows has moved, keeping an idle tick to one counter per row.
    private ulong InputStamp(Job job) {
        var rows = job.StampRows;
        var moved = !job.StampFolded;
        var first = -1;

        for (var index = 0; (index < rows.Length); index++) {
            var version = m_arena.RowVersion(rowOrdinal: rows[index]);

            if (job.StampVersions[index] != version) {
                job.StampVersions[index] = version;
                if (!moved) {
                    first = rows[index];
                }
                moved = true;
            }
        }

        if (!moved) {
            return job.StampValue;
        }

        var hash = ProbeHash.Create();

        foreach (var ordinal in rows) {
            m_arena.AddRowTo(
                hash: ref hash,
                rowOrdinal: ordinal
            );
        }

        job.StampFolded = true;
        job.StampMovedRow = first;
        job.StampValue = hash.Value;

        return job.StampValue;
    }
    // Why a job about to restart restarts: a walk it never started, its rows, the clock, or its headroom.
    private static ArenaSearchRestart RestartCause(Job job, ulong stamp) => ((!job.Running && !job.Done)
        ? ArenaSearchRestart.Started
        : ((job.Stamp == stamp)
            ? ArenaSearchRestart.Headroom
            : ((job.StepState != job.RestartState) ? ArenaSearchRestart.Inputs : ArenaSearchRestart.Clock)));
    // A job's key rows with the held and revision slots, less every installed job's outputs: a job's own landing
    // must not look like an input change and restart it.
    private int[] ResolveStampRows(Job job) {
        var rows = new SortedSet<int>(collection: job.KeyRows);

        if (job.Plan.HeldOrdinal >= 0) {
            _ = rows.Add(item: job.Plan.HeldOrdinal);
        }
        if (job.Plan.RevisionOrdinal >= 0) {
            _ = rows.Add(item: job.Plan.RevisionOrdinal);
        }

        _ = rows.RemoveWhere(match: IsOutput);

        return [.. rows];
    }
    // A change to a job's input rows restarts it. The clock changes only restart a job that can observe it, so a
    // world with ordinary search rules does not discard its walk on every tick.
    private ulong Stamp(Job job, ulong stateStamp) {
        if (!job.TimeSensitive) {
            return stateStamp;
        }

        var hash = ProbeHash.Create();

        hash.Add(value: stateStamp);
        hash.Add(value: m_tick);
        hash.Add(value: m_engineTick);

        return hash.Value;
    }
    // The transposition key of the position the arena holds for one job: its own rows and the move ply its judge
    // reads, folded in a stable order. A chance draw does not advance that ply, so callers pass MovePly rather than
    // their structural level.
    private ulong PositionKey(Job job, int movePly) {
        var hash = ProbeHash.Create();

        foreach (var ordinal in job.KeyRows) {
            m_arena.AddRowTo(
                hash: ref hash,
                rowOrdinal: ordinal
            );
        }

        // Once the walk has met a check against the shared ceilings, the room a later mint finds can differ between
        // two arrivals at one position (one path minted a name the other did not), so the ledger joins the key; before
        // that, nothing stored in the table rests on it. The live watch counts: it holds the checks of the step in
        // flight, which the job's headroom takes in only when the step ends.
        if (
            job.Headroom.Consulted ||
            m_headroom.Consulted
        ) {
            hash.Add(value: LedgerFold());
        }

        // A judge that reads the clock directly, or a row whose value-over-time trait reads it, sees this position
        // only at one tick pair.
        if (job.TimeSensitive) {
            hash.Add(value: m_tick);
            hash.Add(value: m_engineTick);
        }

        hash.Add(value: movePly);

        return hash.Value;
    }
    private bool IsOutput(int rowOrdinal) {
        foreach (var job in m_jobs) {
            var plan = job.Plan;

            if (
                (plan.BestOrdinal == rowOrdinal) ||
                (plan.CountsOrdinal == rowOrdinal) ||
                (plan.LegalOrdinal == rowOrdinal) ||
                (plan.ReachOrdinal == rowOrdinal)
            ) {
                return true;
            }
        }

        return false;
    }
    private void Restart(Job job, ulong stamp, ArenaSearchRestart cause) {
        PopAllScopes(job: job);
        // The new walk has asked nothing of the ceilings yet, and its table holds nothing that rests on them.
        job.Headroom = default;
        m_headroom.Clear();
        job.Restarts++;
        job.LastRestart = cause;
        job.LastRestartRow = ((cause == ArenaSearchRestart.Inputs) ? job.StampMovedRow : -1);
        job.RestartState = job.StepState;
        job.BaseTurn = Slot(rowOrdinal: job.Plan.TurnOrdinal);
        job.Done = false;
        job.Iteration = 0;
        job.Nodes = 0L;
        // A chance node at the root has no move to choose before the draw, so its one pass searches the plan's
        // whole depth rather than deepening toward it.
        job.PassDepth = ((job.Plan.Chance is { AtDepth: 0 })
            ? job.Plan.Depth
            : 1
        );
        job.Running = true;
        job.Stamp = stamp;
        job.TreeActive = false;
        job.PeakStepWork = 0L;
        job.TreeCount = 0;
        job.Work = 0L;
        RestartTransposition(job: job);
        job.TokenCount = m_arena.CellCount(rowOrdinal: job.Plan.TokensOrdinal);

        for (var index = 0; (index < job.TokenKeys.Length); index++) {
            if (!m_arena.TryKeyAt(
                key: out job.TokenKeys[index],
                position: index,
                rowOrdinal: job.Plan.TokensOrdinal
            )) {
                job.TokenKeys[index] = default;
            }
        }

        job.ChanceKeys = ResolveRowKeys(
            count: (job.Plan.Chance?.CellCount ?? 0),
            rowOrdinal: (job.Plan.Chance?.RowOrdinal ?? -1)
        );
        job.ScoreKeys = ResolveRowKeys(
            count: job.Seats.Length,
            rowOrdinal: job.Plan.ScoresOrdinal
        );

        ResetPass(job: job);
    }
    // A fresh iterative-deepening pass over the same root position: the root outputs are recomputed identically
    // every pass, and the running negamax result starts over at the terminal sentinel. The caller owns PassDepth.
    private static void ResetPass(Job job) {
        job.Active = 0;
        job.Alpha = -SearchCapacity.TerminalScoreBound;
        job.Best = -SearchCapacity.TerminalScoreBound;
        job.BestTarget = -1;
        job.BestToken = -1;
        job.Beta = SearchCapacity.TerminalScoreBound;
        job.Root.ChanceSum = Int128.Zero;
        job.Root.ChanceWeight = 0UL;
        job.Count = 0L;
        job.Counts.AsSpan().Clear();
        job.Legal.AsSpan().Clear();
        job.Shape = 0;
        job.Target = 0;
        job.Token = 0;
        job.Wide?.AsSpan().Clear();
    }

    // The clocks the job is searched at: a plan row's advancing or cycling cell answers what the rules read now.
    private ArenaTime Time => ArenaTime.At(
        engineTick: m_engineTick,
        tick: m_tick
    );

    private long Slot(int rowOrdinal) => (m_arena.TryReadLiveNumber(
        key: m_slotKey,
        rowOrdinal: rowOrdinal,
        time: Time,
        value: out var value
    )
        ? value
        : 0L
    );
    private bool TryNumberAt(int rowOrdinal, int position, out long value) => m_arena.TryReadLiveNumberAt(
        position: position,
        rowOrdinal: rowOrdinal,
        time: Time,
        value: out value
    );
    private ArenaSearchView View(int ply) => new(
        Arena: m_arena,
        EngineTick: m_engineTick,
        Ply: ply,
        Tick: m_tick
    );
    private bool Land(Job job, Func<IReadOnlyList<ArenaSearchWrite>, bool> apply) {
        if (!AdmitsAudience(job)) { return false; }
        var plan = job.Plan;

        m_outputs.Clear();

        if (plan.LegalOrdinal >= 0) {
            for (var index = 0; ((index < job.TokenCount) && (index < job.Legal.Length)); index++) {
                m_outputs.Add(item: new ArenaSearchWrite.Cell(
                    Key: job.TokenKeys[index],
                    RowOrdinal: plan.LegalOrdinal,
                    Value: job.Legal[index]
                ));
            }
        }
        if (plan.CountsOrdinal >= 0) {
            for (var index = 0; ((index < job.TokenCount) && (index < job.Counts.Length)); index++) {
                m_outputs.Add(item: new ArenaSearchWrite.Cell(
                    Key: job.TokenKeys[index],
                    RowOrdinal: plan.CountsOrdinal,
                    Value: job.Counts[index]
                ));
            }
        }
        if (plan.BestOrdinal >= 0) {
            if (plan.RevisionOrdinal >= 0) {
                m_outputs.Add(item: new ArenaSearchWrite.Cell(
                    Key: m_bestRevisionKey,
                    RowOrdinal: plan.BestOrdinal,
                    Value: Slot(rowOrdinal: plan.RevisionOrdinal)
                ));
            }
            m_outputs.Add(item: new ArenaSearchWrite.Cell(
                Key: m_bestTokenKey,
                RowOrdinal: plan.BestOrdinal,
                Value: job.BestToken
            ));
            m_outputs.Add(item: new ArenaSearchWrite.Cell(
                Key: m_bestTargetKey,
                RowOrdinal: plan.BestOrdinal,
                Value: job.BestTarget
            ));
            m_outputs.Add(item: new ArenaSearchWrite.Cell(
                Key: m_bestScoreKey,
                RowOrdinal: plan.BestOrdinal,
                Value: job.Best
            ));
        }
        if (
            (plan.ReachOrdinal >= 0) &&
            (job.Wide is { } wide) &&
            (plan.Topology is not null)
        ) {
            // Every reach cell resets through the same clear-then-paint door a caller's own board combination
            // authors, so a wide board needs no dedicated write kind.
            m_outputs.Add(item: new ArenaSearchWrite.ClearBoard(RowOrdinal: plan.ReachOrdinal));

            var held = ((plan.HeldOrdinal >= 0)
                ? Slot(rowOrdinal: plan.HeldOrdinal)
                : -1L
            );

            if (
                (held >= 0L) &&
                (held < job.Legal.Length)
            ) {
                var token = ((int)held);
                var words = WideWordsPerToken(cellCount: plan.CellCount);

                for (var cell = 0; ((cell < plan.CellCount) && (cell < job.ReachKeys.Length)); cell++) {
                    if (WideBit(
                        cell: cell,
                        token: token,
                        wide: wide,
                        words: words
                    )) {
                        m_outputs.Add(item: new ArenaSearchWrite.Cell(
                            Key: job.ReachKeys[cell],
                            RowOrdinal: plan.ReachOrdinal,
                            Value: 1L
                        ));
                    }
                }
            }
        }
        if (m_outputs.Count == 0) {
            return false;
        }
        if (apply(m_outputs)) {
            return true;
        }

        m_narrate?.Invoke(
            "state.search",
            $"[state.search: job '{plan.Name}' finished but its outputs were refused by the mutation door]"
        );

        return false;
    }
}
