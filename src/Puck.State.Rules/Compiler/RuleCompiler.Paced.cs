namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // How a paced fold is written, quoted by every refusal that names it.
    private const string PacedFoldShape = "row[key] = argmax(members, m -> score, perTick: n) ?? fallback";

    // Whether a write's source is a paced fold: the fold alone, or the fold answered by `?? fallback`. Every other
    // program holding a paced fold is refused where its fold compiles (ResolveFold), so this is the one shape a
    // paced fold reaches the evaluator in.
    private static bool IsPacedSource(ExpressionProgram? expression) =>
        (expression is { Instructions: [{ Payload: InstructionPayload.Fold { PerTick: > 0 } }, ..] instructions }) &&
        ((instructions.Count == 1) || (instructions[^1].Operation == ExpressionOp.Coalesce));

    /// <summary>Compiles a write into a paced row whose source is a paced arg fold
    /// (<c>row[key] = argmax(members, m -&gt; score, perTick: n) ?? fallback</c>) into its one door,
    /// <see cref="PacedFoldEffect"/>.</summary>
    /// <remarks>The fold is compiled alone, the one place <see cref="RuleCompileContext.PacedFold"/> admits a
    /// <c>perTick</c>, and the fallback apart from it, both in the answer row's kind. The inputs the walk stamps are
    /// the fold's row and every cell its body reads; a body that reads anything whose value moves without a write (the
    /// tick, the search ply, a host fact, a value-over-time row) is refused, since no stamp could see it move.</remarks>
    private static PacedFoldEffect ResolvePacedWrite(StateChannelRef rowName, StateRowDeclaration row, LiveRow? liveRow, StateChannelRef? key, StateWriteKind write, ExpressionProgram expression, string ruleName, RuleCompileContext context, string verb) {
        RuleException Refuse(string detail) => new(detail: $"'{verb}' {rowName}: {detail}", refusal: RuleRefusal.EffectSourceAmbiguous, ruleName: ruleName);

        if (!row.Paced) {
            throw Refuse(detail: $"a paced fold lands in a paced row, and '{rowName}' is not one: declare it `paced`");
        }
        if ((write != StateWriteKind.Set) || (liveRow is not null)) {
            throw Refuse(detail: $"a paced fold is set into one named row's cell ({PacedFoldShape})");
        }

        var instructions = expression.Instructions;

        if (instructions.Count == 1) {
            throw Refuse(detail: $"a paced fold lands an answer even when no member scores, so it names what lands then: {PacedFoldShape}");
        }

        var paced = (InstructionPayload.Fold)instructions[0].Payload!;

        if (instructions[0].Operation is not (ExpressionOp.ArgMinimum or ExpressionOp.ArgMaximum)) {
            throw Refuse(detail: "only argmin and argmax are paced: their answer is one member, the best a walk has met");
        }

        var destination = ResolveDestination(context: context, key: key, row: row, ruleName: ruleName, verb: verb);
        CompiledProgram foldProgram;

        context.PacedFold = true;
        try {
            foldProgram = CompileExpression(
                context: context,
                expression: new ExpressionProgram(Instructions: [instructions[0]]) { Subprograms = expression.Subprograms },
                kind: row.Kind,
                ruleName: ruleName,
                verb: verb
            );
        } finally {
            context.PacedFold = false;
        }
        if (foldProgram.Tokens is not [{ Fold: { } fold }]) {
            throw Refuse(detail: $"a paced fold's member lands as it is, so the members' row is of the answer row's kind={StateSpelling.Kind(kind: row.Kind)}");
        }

        var bindingScope = context.BindingScope;
        CompiledProgram fallback;

        context.BindingScope = [.. bindingScope ?? [], BoundKey.Write];
        try {
            fallback = CompileExpression(
                context: context,
                expression: new ExpressionProgram(Instructions: [.. instructions.Skip(count: 1).Take(count: (instructions.Count - 2))]) { Subprograms = expression.Subprograms },
                kind: row.Kind,
                ruleName: ruleName,
                verb: verb
            );
        } finally {
            context.BindingScope = bindingScope;
        }

        var facts = new RuleNeedsBuilder();

        RuleDataflow.CollectExpressionSchedulingFacts(into: facts, tokens: fold.Body);
        if (facts.Build().Volatile) {
            throw Refuse(detail: "a paced fold's body reads only state, since what it reads is stamped to restart the walk when it moves: the tick, the search ply and a host fact move with no write");
        }

        if (fold.Body.Tokens.Any(predicate: static token => (token.Operand is LocalOperand { Source: null }))) {
            throw Refuse(detail: "a paced fold's body reads a local whose reads the compiler cannot name, so no stamp sees it move; read the state it is computed from");
        }

        var inputs = new List<CellAccess> { new(Key: default, RowOrdinal: fold.RowOrdinal) };

        foreach (var read in RuleDataflow.DistinctReads(tokens: fold.Body).Prepend(element: inputs[0])) {
            if (context.FindRowAt(rowOrdinal: read.RowOrdinal) is { } input && (input.IsAdvancing || input.IsEasing || input.IsCycling || input.HostOwned)) {
                throw Refuse(detail: $"a paced fold's body reads '{input.Name.Value}', whose values move with time or are served by a host, so no stamp sees them move; read a row rules write");
            }
            if (!inputs.Contains(item: read)) {
                inputs.Add(item: read);
            }
        }

        var fields = new int[StatePace.Fields.Count];

        for (var index = 0; (index < fields.Length); index++) {
            fields[index] = ResolveRowOrdinal(context: context, name: StatePace.FieldRow(row: row.Name, field: StatePace.Fields[index]).Value);
        }

        return new PacedFoldEffect(
            describe: $"{verb} {rowName}.{destination.Spelling} := {(fold.Operation == ExpressionOp.ArgMinimum ? "argmin" : "argmax")}({fold.Describe}, perTick: {paced.PerTick}) ?? expression[{fallback.Length}]",
            fallback: CompiledValueSource.FromExpression(expression: fallback, kind: row.Kind),
            fieldRows: fields,
            fold: fold,
            inputs: [.. inputs],
            key: destination.Key,
            keyFrom: destination.KeyFrom,
            perTick: paced.PerTick,
            rowOrdinal: ResolveRowOrdinal(context: context, name: rowName.Spelling)
        );
    }
}
