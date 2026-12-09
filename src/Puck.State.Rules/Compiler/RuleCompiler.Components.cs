using System.Numerics;

namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // A components transform reads and writes plain keyed rows: no traits (a timed row's numbers move with the clock, so
    // no change feed names them), no eviction, no pool. What it publishes is exact, so an output declares no bounds and
    // is a row only the rules write, and a summed amount declares bounds whose sum over every member fits an Int.
    private static ArenaTransform.Components ResolveComponents(RuleCompileContext context, StateTransform.Components components,
        List<int> reads, List<int> writes, string ruleName) {
        RuleException Invalid(string detail) => new(detail: $"components: {detail}", refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);
        var named = new HashSet<int>();

        (int Ordinal, StateRowDeclaration Row) Keyed(StateChannelRef reference, string role, bool publishes, bool members = false) {
            var name = reference.Spelling;
            var row = (context.FindRow(name: name) ?? throw Invalid(detail: $"'{role}' names no state row '{name}'"));
            var ordinal = ResolveRowOrdinal(context: context, name: row.Name.Value);

            if ((row.Shape != RowShape.Keyed) || row.Evicts || row.IsAdvancing || row.IsCycling || row.IsEasing || context.Catalog.IsPoolRow(rowOrdinal: ordinal)) {
                throw Invalid(detail: $"'{role}' row '{name}' must be a keyed row without traits, eviction or a pool");
            }
            if ((row.Kind != CellKind.Int) && !(members && (row.Kind == CellKind.Bool))) {
                throw Invalid(detail: $"'{role}' row '{name}' must hold Int cells");
            }
            if (publishes && ((row.Min is not null) || (row.Max is not null) || !context.AdmitsPublication(name: name))) {
                throw Invalid(detail: $"'{role}' row '{name}' must be ruleOwned and declare no bounds, since what the projection publishes is exact");
            }
            if (!named.Add(item: ordinal)) { throw Invalid(detail: $"'{role}' names '{name}', which another of its rows names too"); }
            (publishes ? writes : reads).Add(item: ordinal);
            return (ordinal, row);
        }

        var members = Keyed(reference: components.Members, role: "members", publishes: false, members: true).Ordinal;
        var from = Keyed(reference: components.From, role: "from", publishes: false).Ordinal;
        var to = Keyed(reference: components.To, role: "to", publishes: false).Ordinal;
        var active = ((components.Active is { } switches) ? Keyed(reference: switches, role: "active", publishes: false).Ordinal : -1);
        var memberCapacity = ((int)context.RowCapacity(rowOrdinal: members));
        var linkCapacity = ((int)Math.Max(val1: context.RowCapacity(rowOrdinal: from), val2: Math.Max(val1: context.RowCapacity(rowOrdinal: to),
            val2: ((active >= 0) ? context.RowCapacity(rowOrdinal: active) : 0L))));

        int Output(StateChannelRef reference, string role, long room) {
            var ordinal = Keyed(reference: reference, role: role, publishes: true).Ordinal;

            if (context.RowCapacity(rowOrdinal: ordinal) < room) {
                throw Invalid(detail: $"'{role}' row '{reference.Spelling}' needs room for {room} cells");
            }
            return ordinal;
        }

        var labels = Output(reference: components.Labels, role: "labels", room: memberCapacity);
        var sums = new List<ArenaComponentSum>();

        foreach (var sum in (components.Sums ?? [])) {
            if (sum is null) { throw Invalid(detail: "a sum is empty"); }
            var (of, amounts) = Keyed(reference: sum.Of, role: "sums.of", publishes: false);
            var widest = BigInteger.Max(left: BigInteger.Abs(value: (amounts.Min ?? long.MinValue)), right: BigInteger.Abs(value: (amounts.Max ?? long.MaxValue)));

            if ((amounts.Min is null) || (amounts.Max is null) || ((widest * memberCapacity) > long.MaxValue)) {
                throw Invalid(detail: $"'sums.of' row '{sum.Of.Spelling}' must declare bounds whose sum over {memberCapacity} members fits an Int");
            }
            var held = ((sum.Held is { } copy) ? Output(reference: copy, role: "sums.held", room: memberCapacity) : -1);

            if ((components.Changed is not null) && (held < 0)) {
                throw Invalid(detail: $"sum of '{sum.Of.Spelling}' needs a 'held' row, since 'changed' marks members for rules that read their shares");
            }
            sums.Add(item: new ArenaComponentSum(Held: held, Into: Output(reference: sum.Into, role: "sums.into", room: memberCapacity), Of: of));
        }
        var changed = ((components.Changed is { } marks) ? Output(reference: marks, role: "changed", room: memberCapacity) : -1);
        var revision = -1;
        var revisionText = string.Empty;

        if (components.Revision is { } stamp) {
            if (changed < 0) { throw Invalid(detail: "'revision' records the revision of the rules that sweep 'changed', which it names none of"); }
            var row = (context.FindRow(name: stamp.Spelling) ?? throw Invalid(detail: $"'revision' names no state row '{stamp.Spelling}'"));

            revision = ResolveRowOrdinal(context: context, name: row.Name.Value);
            if ((row.Shape != RowShape.Slot) || (row.Kind != CellKind.Text) || !context.AdmitsPublication(name: stamp.Spelling) || !named.Add(item: revision)) {
                throw Invalid(detail: $"'revision' row '{stamp.Spelling}' must be a ruleOwned Text slot no other of its rows names");
            }
            writes.Add(item: revision);
            revisionText = context.RevisionOfSweeps(name: components.Changed!.Spelling);
        }

        return new ArenaTransform.Components(
            Active: active,
            Changed: changed,
            From: from,
            Labels: labels,
            LinkCapacity: linkCapacity,
            MemberCapacity: memberCapacity,
            Members: members,
            Revision: revision,
            RevisionText: revisionText,
            Slot: InternKey(context: context, name: StateRow.SlotKey.Value),
            Sums: sums,
            To: to
        );
    }
    // The most a firing can do: walk every input row against its copy, rebuild the graph (each member relabelled at most
    // log2 of the members times while edges arrive, each link end visited by a walk), and rewrite every output cell of
    // every member that left and every member that stands, each read back once.
    private static RuleWork ComponentsWork(RuleCompileContext context, ArenaTransform.Components components) {
        var members = ((long)components.MemberCapacity);
        var links = ((long)components.LinkCapacity);
        var inputs = ((members * (1L + components.Sums.Count)) + (links * ((components.Active >= 0) ? 3L : 2L)));
        var graph = ((members * (1L + BitOperations.Log2(value: ((ulong)Math.Max(val1: 1L, val2: members))))) + (2L * links));
        var outputs = 0L;

        void Output(int row, long cells) {
            if (row >= 0) { outputs += ((cells * 2L) * TransformWork.LiveWrite(context: context, rowOrdinal: row)); }
        }

        Output(row: components.Labels, cells: (2L * members));
        foreach (var sum in components.Sums) {
            Output(row: sum.Into, cells: (2L * members));
            Output(row: sum.Held, cells: (2L * members));
        }
        Output(row: components.Changed, cells: (2L * members));
        Output(row: components.Revision, cells: 1L);
        return RuleWork.Known(units: (((inputs * TransformWork.Door) + (8L * graph)) + outputs));
    }
}
