using System.Globalization;

namespace Puck.State.Rules;

public static partial class RuleCompiler {
    /// <summary>Compiles a pattern row's value expression for one zone: inside it, a state token keyed
    /// <c>$token</c> reads the current token's cell of a row keyed over <paramref name="tokenDomain"/>.</summary>
    /// <param name="context">The compile context.</param>
    /// <param name="pattern">The pattern row carrying the expression.</param>
    /// <param name="tokenDomain">The zone's token domain.</param>
    /// <param name="ruleName">The rule or console verb the compile answers for.</param>
    /// <param name="tokens">The compiled postfix program, on success.</param>
    /// <param name="reason">The refusal, on failure.</param>
    /// <returns><see langword="true"/> when the expression compiles in the pattern's kind.</returns>
    public static bool TryCompilePatternValue(RuleCompileContext context, PatternRow pattern, string tokenDomain, string ruleName, out CompiledExpressionToken[]? tokens, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: context);
        ArgumentNullException.ThrowIfNull(argument: pattern);

        var scope = context.BindingScope;

        context.BindingScope = [BoundKey.Token, BoundKey.Previous];
        try {
            tokens = CompileExpression(
                context: context,
                expression: pattern.Value,
                kind: pattern.Kind,
                ruleName: ruleName,
                verb: $"pattern '{pattern.Name}' value"
            );

            foreach (var token in tokens) {
                if (
                    (token.Operand is IStateAddressedOperand { KeyFrom: { Binding: BoundKey.Token or BoundKey.Previous } } operand) &&
                    ((context.FindRowAt(rowOrdinal: operand.RowOrdinal) is not { } row) || (row.EffectiveDomain is not StateDomain.KeysOf keysOf) ||
                        !context.TokensAreKeysOf(keyDomain: keysOf.Row.Value, tokenDomain: tokenDomain))
                ) {
                    reason = $"pattern '{pattern.Name}' value reads a row by $token or $previous which must be keyed over token domain '{tokenDomain}', or over a row declaring every key of that full domain";
                    tokens = null;

                    return false;
                }
            }

            reason = string.Empty;

            return true;
        } catch (RuleException exception) {
            reason = exception.Message;
            tokens = null;

            return false;
        } finally {
            context.BindingScope = scope;
        }
    }

    private static ResolvedOperand ResolveBoardOperand(ChannelCall call, string name, StateChannelRef? key, string ruleName, RuleCompileContext context) {
        RuleException Invalid(string detail) => new(
            detail: detail,
            refusal: RuleRefusal.StateCellUnaddressable,
            ruleName: ruleName
        );
        var tokens = call.Tokens();

        if (
            (tokens.Length < 3) ||
            ((tokens.Length < 4) && (tokens[1] is not ("canonical" or "fingerprint")))
        ) {
            throw Invalid(detail: "board query requires $board:<operation>:<row>:<arguments>");
        }

        var row = context.FindRow(name: tokens[2]);

        if (
            (row?.EffectiveDomain is not StateDomain.CellsOf board) ||
            (context.FindTopology(name: board.Topology) is not { } topology)
        ) {
            throw Invalid(detail: $"'{tokens[2]}' names no discrete board row");
        }

        var kind = (tokens[1] switch {
            "neighbour" => BoardQueryKind.Neighbour,
            "pathCost" => BoardQueryKind.PathCost,
            "jumpDistance" => BoardQueryKind.JumpDistance,
            "mask" => BoardQueryKind.Mask,
            "canonical" => BoardQueryKind.Canonical,
            "fingerprint" => BoardQueryKind.Fingerprint,
            "offset" => BoardQueryKind.Offset,
            "attacks" => BoardQueryKind.Attacks,
            "component" => BoardQueryKind.Component,
            "boundary" => BoardQueryKind.Boundary,
            "boundaryAt" => BoardQueryKind.BoundaryAt,
            "enclosedAt" => BoardQueryKind.EnclosedAt,
            _ => throw Invalid(detail: $"unknown board operation '{tokens[1]}'"),
        });

        if (
            (kind is BoardQueryKind.Mask) &&
            (topology.CellCount > BoardMask.MaxCells)
        ) {
            throw Invalid(detail: $"{tokens[1]} reads at most {BoardMask.MaxCells} cells as bits; '{board.Topology}' has {topology.CellCount} — a wider board's set algebra is the boardCombine transform");
        }
        if (
            (kind is BoardQueryKind.Offset) &&
            (topology.Kind is not (TopologyKind.Grid or TopologyKind.Hex))
        ) {
            throw Invalid(detail: $"'{tokens[1]}' requires a Grid or Hex topology, not {topology.Kind}");
        }

        CompiledCellRef? keyFrom = null;
        CompiledCellRef? pathTargetFrom = null;
        var literalKey = default(CellKey);

        if (kind is not (BoardQueryKind.Mask or BoardQueryKind.Canonical or BoardQueryKind.Fingerprint)) {
            if (TryResolveDynamicKey(
                cell: out var dynamicKey,
                context: context,
                keyFieldLabel: "key",
                reference: key,
                ruleName: ruleName,
                verb: "board"
            )) {
                keyFrom = dynamicKey;
            } else if (
                (key is null) ||
                !topology.TryCell(
                cell: out _,
                key: key.Spelling
            )
            ) {
                throw Invalid(detail: "board query key must name a source cell or use a validated dynamic key");
            } else {
                literalKey = InternKey(
                    context: context,
                    name: key.Spelling
                );
            }
        } else if (key is not null) {
            throw Invalid(detail: $"{tokens[1]} does not accept key");
        }

        BoardQuery query;
        var boundsFrom = default(BoardBoundsFrom);

        if (kind is (BoardQueryKind.Canonical or BoardQueryKind.Fingerprint)) {
            if (tokens.Length != 3) {
                throw Invalid(detail: $"{tokens[1]} takes no arguments beyond the row");
            }

            query = ((kind == BoardQueryKind.Canonical)
                ? new BoardCanonicalQuery(topology: topology)
                : new BoardFingerprintQuery(topology: topology)
            );
        } else if (kind == BoardQueryKind.Mask) {
            if (
                (tokens.Length != 5) ||
                (row.Kind is not (CellKind.Int or CellKind.Bool)) ||
                !TryBoardInteger(call: call, context: context, literal: out var lower, live: out var lowerFrom, ruleName: ruleName, token: 3) ||
                !TryBoardInteger(call: call, context: context, literal: out var upper, live: out var upperFrom, ruleName: ruleName, token: 4) ||
                ((lowerFrom is null) && (upperFrom is null) && (lower > upper))
            ) {
                throw Invalid(detail: "mask requires <min>:<max> bounds, each a whole number or a value the rule computes, min <= max when both are literal, on an integer or boolean board row");
            }

            boundsFrom = new BoardBoundsFrom(BoundaryLower: null, BoundaryUpper: null, Lower: lowerFrom, Upper: upperFrom);
            query = new BoardMaskQuery(
                liveRanges: boundsFrom.IsLive,
                lower: lower,
                planes: (BoardMask.TryPlaneWindow(
                    catalog: context.Catalog,
                    lower: out var planeLower,
                    row: row,
                    rowOrdinal: ResolveRowOrdinal(
                        context: context,
                        name: row.Name.Value
                    ),
                    width: out var planeWidth
                )
                    ? (planeLower, planeWidth)
                    : null),
                topology: topology,
                upper: upper
            );
        } else if (kind == BoardQueryKind.JumpDistance) {
            var dynamicTarget = ((tokens.Length == 6) && (tokens[3] == "cell"));
            var target = 0;

            if ((row.Kind is not (CellKind.Int or CellKind.Bool)) ||
                (!dynamicTarget && ((tokens.Length != 4) || !topology.TryCell(tokens[3], out target)))) {
                throw Invalid(detail: "jumpDistance requires <targetCell> or cell:<row>:<key> on an integer or boolean board row");
            }
            if (dynamicTarget) {
                pathTargetFrom = ResolveCellRef(channel: name, context: context, key: tokens[5], row: tokens[4], ruleName: ruleName);
                if (pathTargetFrom.Value.Kind != CellKind.Int) {
                    throw Invalid(detail: "jumpDistance requires an integer cell:<row>:<key> destination ordinal");
                }
            }
            query = new BoardJumpDistanceQuery(target: target, targetIsLive: dynamicTarget, topology: topology);
        } else if (kind == BoardQueryKind.PathCost) {
            if (row.Kind != CellKind.Int) {
                throw Invalid(detail: "pathCost requires <targetCell>:<maxCost>:<maxVisits> or cell:<row>:<key>:<maxCost>:<maxVisits> on an integer terrain row");
            }

            // A dynamic target — 'cell:<row>:<key>' — reads its live integer value as the destination ordinal every
            // evaluation, instead of the literal ordinal a plain target takes at compile time alone.
            var dynamicTarget = ((tokens.Length == 8) && string.Equals(
                a: tokens[3],
                b: "cell",
                comparisonType: StringComparison.Ordinal
            ));
            var argumentsStart = 4;
            var target = 0;

            if (dynamicTarget) {
                argumentsStart = 6;
                pathTargetFrom = ResolveCellRef(
                    channel: name,
                    context: context,
                    key: tokens[5],
                    row: tokens[4],
                    ruleName: ruleName
                );
            } else if (
                (tokens.Length != 6) ||
                !topology.TryCell(
                tokens[3],
                out target
            )
            ) {
                throw Invalid(detail: "pathCost requires <targetCell>:<maxCost>:<maxVisits> or cell:<row>:<key>:<maxCost>:<maxVisits> on an integer terrain row");
            }

            if (
                !long.TryParse(
                tokens[argumentsStart],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var cost
            ) ||
                (cost < 0) ||
                !int.TryParse(
                tokens[(argumentsStart + 1)],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var visits
            ) ||
                (visits < 1) ||
                (visits > topology.CellCount)
            ) {
                throw Invalid(detail: "pathCost requires <targetCell>:<maxCost>:<maxVisits> or cell:<row>:<key>:<maxCost>:<maxVisits> on an integer terrain row");
            }

            query = new BoardPathCostQuery(
                maxCost: cost,
                maxVisits: visits,
                target: target,
                targetIsLive: dynamicTarget,
                topology: topology
            );
        } else if (kind is BoardQueryKind.Component or BoardQueryKind.Boundary or BoardQueryKind.BoundaryAt or BoardQueryKind.EnclosedAt) {
            var boundary = (kind != BoardQueryKind.Component);
            var arity = (boundary
                ? 8
                : 6
            );
            var boundaryLower = 0L;
            var boundaryUpper = 0L;
            CompiledCellRef? boundaryLowerFrom = null;
            CompiledCellRef? boundaryUpperFrom = null;

            // Each bound is a literal or a value the rule computes; a literal pair must be ordered, and a computed one
            // is ordered by the rule (an empty range floods nothing). The visit budget prices the flood, so it is a
            // literal.
            if (
                (tokens.Length != arity) ||
                (row.Kind is not (CellKind.Int or CellKind.Bool)) ||
                !TryBoardInteger(call: call, context: context, literal: out var memberLower, live: out var memberLowerFrom, ruleName: ruleName, token: 3) ||
                !TryBoardInteger(call: call, context: context, literal: out var memberUpper, live: out var memberUpperFrom, ruleName: ruleName, token: 4) ||
                ((memberLowerFrom is null) && (memberUpperFrom is null) && (memberLower > memberUpper)) ||
                (boundary && (
                    !TryBoardInteger(call: call, context: context, literal: out boundaryLower, live: out boundaryLowerFrom, ruleName: ruleName, token: 5) ||
                    !TryBoardInteger(call: call, context: context, literal: out boundaryUpper, live: out boundaryUpperFrom, ruleName: ruleName, token: 6) ||
                    ((boundaryLowerFrom is null) && (boundaryUpperFrom is null) && (boundaryLower > boundaryUpper)))) ||
                !int.TryParse(
                tokens[(arity - 1)],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var componentVisits
            ) ||
                (componentVisits < 1) ||
                (componentVisits > topology.CellCount)
            ) {
                throw Invalid(detail: (boundary
                    ? $"{tokens[1]} requires <min>:<max>:<boundaryMin>:<boundaryMax>:<maxVisits> on an integer or boolean board row, each bound a whole number or a value the rule computes and the visits a literal"
                    : "component requires <min>:<max>:<maxVisits> on an integer or boolean board row, each bound a whole number or a value the rule computes and the visits a literal"));
            }

            boundsFrom = new BoardBoundsFrom(
                BoundaryLower: boundaryLowerFrom,
                BoundaryUpper: boundaryUpperFrom,
                Lower: memberLowerFrom,
                Upper: memberUpperFrom
            );
            query = new BoardComponentQuery(
                boundaryLower: boundaryLower,
                boundaryUpper: boundaryUpper,
                kind: kind,
                liveRanges: boundsFrom.IsLive,
                lower: memberLower,
                maxVisits: componentVisits,
                planes: (BoardMask.TryPlaneWindow(
                    catalog: context.Catalog,
                    lower: out var componentPlaneLower,
                    row: row,
                    rowOrdinal: ResolveRowOrdinal(
                        context: context,
                        name: row.Name.Value
                    ),
                    width: out var componentPlaneWidth
                )
                    ? (componentPlaneLower, componentPlaneWidth)
                    : null),
                topology: topology,
                upper: memberUpper
            );
        } else if (kind == BoardQueryKind.Attacks) {
            if (
                (tokens.Length != 6) ||
                (row.Kind is not (CellKind.Int or CellKind.Bool)) ||
                !long.TryParse(
                tokens[3],
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var attackLower
            ) ||
                !long.TryParse(
                tokens[4],
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var attackUpper
            ) ||
                (attackLower > attackUpper)
            ) {
                throw Invalid(detail: "attacks requires <min>:<max> integer bounds, min <= max, on an integer or boolean board row");
            }

            var directionNames = tokens[5].Split(separator: ',');

            if (directionNames.Length is < 1 or > 4) {
                throw Invalid(detail: "attacks requires 1..4 comma-separated directions");
            }

            var directions = new int[directionNames.Length];

            for (var index = 0; (index < directionNames.Length); index++) {
                var directionOrdinal = topology.Direction(token: directionNames[index]);

                if (directionOrdinal < 0) {
                    throw Invalid(detail: $"'{directionNames[index]}' is not a direction valid for its topology");
                }

                directions[index] = directionOrdinal;
            }

            query = new BoardAttacksQuery(
                directions: directions,
                lower: attackLower,
                topology: topology,
                upper: attackUpper
            );
        } else if (kind == BoardQueryKind.Offset) {
            if (
                (tokens.Length != 5) ||
                !int.TryParse(
                tokens[3],
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var dx
            ) ||
                !int.TryParse(
                tokens[4],
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var dz
            )
            ) {
                throw Invalid(detail: "offset requires <dx>:<dz>, both signed integers");
            }

            query = new BoardOffsetQuery(
                dx: dx,
                dz: dz,
                topology: topology
            );
        } else {
            if (tokens.Length != 4) {
                throw Invalid(detail: "neighbour requires exactly one direction token");
            }

            var direction = topology.Direction(token: tokens[3]);

            if (direction < 0) {
                throw Invalid(detail: $"'{tokens[3]}' is not a direction of '{board.Topology}'");
            }

            query = new BoardNeighbourQuery(
                direction: direction,
                topology: topology
            );
        }

        return new ResolvedOperand(
            describe: name,
            operand: new BoardOperand(
                board: query,
                key: literalKey,
                keyFrom: keyFrom,
                rowOrdinal: ResolveRowOrdinal(
                    context: context,
                    name: row.Name.Value
                ),
                targetFrom: pathTargetFrom,
                boundsFrom: boundsFrom
            )
        );
    }
    // A board query's integer argument at token position `token`: a literal the query keeps, or a value the rule
    // computes while it runs (a local, a cell, an expression), compiled to an address the operand reads as an integer
    // every evaluation. False when the argument is neither.
    private static bool TryBoardInteger(ChannelCall call, int token, string ruleName, RuleCompileContext context, out long literal, out CompiledCellRef? live) {
        literal = 0L;
        live = null;

        var index = (token - 1);

        if (((uint)index) >= ((uint)call.Arguments.Count)) {
            return false;
        }

        switch (call.Arguments[index]) {
            case ChannelArgument.Number number when ((decimal.Truncate(d: number.Value) == number.Value) && (number.Value >= long.MinValue) && (number.Value <= long.MaxValue)):
                literal = ((long)number.Value);

                return true;
            case ChannelArgument.Word word:
                return long.TryParse(
                    word.Text,
                    NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out literal
                );
            case ChannelArgument.Expression expression:
                if (TryFoldContextFree(expression: expression.Program, kind: out var kind, raw: out var raw)) {
                    literal = raw;

                    return (kind == CellKind.Int);
                }

                live = CompileKeyExpression(
                    context: context,
                    expression: expression.Program,
                    ruleName: ruleName,
                    where: $"board {call.Arguments[0]} bound"
                );

                return true;
            default:
                return false;
        }
    }
    // $match:<pattern>:<row>[:<direction>|:any][:<facet>] — a board source walks the ray from the operand key's
    // origin cell (exclusive) in the named direction, or every direction under `any`; an ordered zone reads the
    // pattern's attribute row in pile order; a keyed row reads its own cells in cell order.
    private static ResolvedOperand ResolvePatternOperand(ChannelCall call, string name, StateChannelRef? key, string ruleName, RuleCompileContext context) {
        RuleException Invalid(string detail) => new(
            detail: detail,
            refusal: RuleRefusal.StateCellUnaddressable,
            ruleName: ruleName
        );
        var tokens = call.Tokens();

        if (tokens.Length is < 3 or > 6) {
            throw Invalid(detail: "pattern match requires $match:<pattern>:<row>[:<direction>|:any][:prefix|:cell|:distance|:at|:length][:<occurrence>]");
        }

        var patternRow = (FindPatternRow(
            context: context,
            name: tokens[1]
        ) ?? throw Invalid(detail: $"'{tokens[1]}' names no pattern"));

        if (!context.TryPattern(
            name: tokens[1],
            pattern: out var compiledPattern,
            reason: out var patternReason
        )) {
            throw Invalid(detail: patternReason);
        }

        var facet = MatchFacet.Accept;
        var occurrence = 0;
        StateRowDeclaration? row = null;

        if (!TryResolveLiveRow(
            argument: call.Arguments[1],
            context: context,
            name: tokens[2],
            row: out var live,
            ruleName: ruleName,
            where: $"'{name}' row"
        )) {
            row = (context.FindRow(name: tokens[2]) ?? throw Invalid(detail: $"'{tokens[2]}' names no state row"));
        } else {
            live!.CollectFacts(into: context.Needs);
        }

        var table = live?.Table;
        var domain = ((live is null)
            ? row!.EffectiveDomain
            : ((table is not null)
                ? new StateDomain.KeysOf(
                    Ordered: true,
                    Row: CellName.Parse(candidate: table.TokenDomain)
                )
                : (context.FindRowAt(rowOrdinal: live.Family!.Value.FirstOrdinal)?.EffectiveDomain ?? new StateDomain.Slot())
        ));
        var rowKind = ((live is null)
            ? row!.Kind
            : ((table is not null)
                ? table.Kind
                : (context.FindRowAt(rowOrdinal: live.Family!.Value.FirstOrdinal)?.Kind ?? CellKind.Int)
        ));
        var rowOrdinal = ((live is null)
            ? ResolveRowOrdinal(
                context: context,
                name: tokens[2]
            )
            : -1
        );
        var attributeOrdinal = -1;
        BoardNeighbourQuery? board = null;
        CellKind kind;
        CompiledCellRef? keyFrom = null;
        var literalKey = default(CellKey);

        if (domain is StateDomain.CellsOf declaredBoard) {
            if (tokens.Length < 4) {
                throw Invalid(detail: "a board source requires a direction or any");
            }

            var topology = (context.FindTopology(name: declaredBoard.Topology) ?? throw Invalid(detail: $"'{tokens[2]}' names no compiled topology"));
            var every = (tokens[3] == "any");
            var direction = (every
                ? -1
                : topology.Direction(token: tokens[3])
            );

            if (
                (direction < 0) &&
                !every
            ) {
                throw Invalid(detail: $"'{tokens[3]}' is not a direction of '{declaredBoard.Topology}'");
            }
            if (tokens.Length >= 5) {
                facet = (tokens[4] switch {
                    "prefix" when !every => MatchFacet.Prefix,
                    "cell" when !every => MatchFacet.Cell,
                    "distance" when !every => MatchFacet.Distance,
                    "mask" when every => MatchFacet.DirectionMask,
                    "count" when every => MatchFacet.DirectionCount,
                    "at" when !every => MatchFacet.At,
                    "length" when !every => MatchFacet.Length,
                    _ => throw Invalid(detail: $"'{tokens[4]}' is not a facet for this source: prefix, cell, distance, at or length on one direction, mask or count over any"),
                });
            }
            if (tokens.Length == 6) {
                if (
                    (facet is not (MatchFacet.At or MatchFacet.Length)) ||
                    !int.TryParse(tokens[5], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out occurrence) ||
                    (occurrence < 0)
                ) {
                    throw Invalid(detail: "only at and length take a non-negative occurrence ordinal");
                }
            }
            if (TryResolveDynamicKey(
                cell: out var dynamicKey,
                context: context,
                keyFieldLabel: "key",
                reference: key,
                ruleName: ruleName,
                verb: "match"
            )) {
                keyFrom = dynamicKey;
            } else if (
                (key is null) ||
                !topology.TryCell(
                cell: out _,
                key: key.Spelling
            )
            ) {
                throw Invalid(detail: "a board source's key must name the origin cell or use a validated dynamic key");
            } else {
                literalKey = InternKey(
                    context: context,
                    name: key.Spelling
                );
            }

            board = new BoardNeighbourQuery(
                direction: direction,
                topology: topology
            );
            kind = CellKind.Int;
        } else {
            if (tokens.Length > 5) {
                throw Invalid(detail: "a zone or keyed source takes no direction");
            }
            if (tokens.Length >= 4) {
                facet = (tokens[3] switch {
                    "prefix" => MatchFacet.Prefix,
                    "at" => MatchFacet.At,
                    "length" => MatchFacet.Length,
                    _ => throw Invalid(detail: $"'{tokens[3]}' is not a facet for a word source; prefix, at or length is"),
                });
            }
            if (tokens.Length == 5) {
                if (
                    (facet is not (MatchFacet.At or MatchFacet.Length)) ||
                    !int.TryParse(tokens[4], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out occurrence) ||
                    (occurrence < 0)
                ) {
                    throw Invalid(detail: "only at and length take a non-negative occurrence ordinal");
                }
            }
            if (
                (key is not null) &&
                (domain is StateDomain.Ring)
            ) {
                throw Invalid(detail: "a history source takes no key");
            }
            if (TryResolveDynamicKey(
                cell: out var startKey,
                context: context,
                keyFieldLabel: "key",
                reference: key,
                ruleName: ruleName,
                verb: "match"
            )) {
                keyFrom = startKey;
            } else if (key is not null) {
                if (!CellName.TryParse(
                    candidate: key.Spelling,
                    name: out _,
                    reason: out _
                )) {
                    throw Invalid(detail: "a word source's key must name the token the word starts at, or use a validated dynamic key");
                }

                literalKey = InternKey(
                    context: context,
                    name: key.Spelling
                );
            }

            if (domain is StateDomain.KeysOf { Ordered: true } zone) {
                if (patternRow.Value is not null) {
                    if (!TryCompilePatternValue(
                        context: context,
                        pattern: patternRow,
                        reason: out var valueReason,
                        ruleName: ruleName,
                        tokenDomain: zone.Row.Value,
                        tokens: out var tokenExpression
                    )) {
                        throw Invalid(detail: valueReason);
                    }

                    return new ResolvedOperand(
                        describe: name,
                        operand: new PatternOperand(
                            attributeOrdinal: -1,
                            board: null,
                            key: literalKey,
                            keyFrom: keyFrom,
                            matchFacet: facet,
                            occurrence: occurrence,
                            pattern: compiledPattern!,
                            rowFrom: live,
                            rowOrdinal: rowOrdinal,
                            tokenExpression: (CompiledProgram?)tokenExpression
                        )
                    );
                }

                var attribute = (patternRow.Attribute ?? throw Invalid(detail: $"pattern '{patternRow.Name}' reads a zone and so needs an attribute row or a value expression"));
                var attributeRow = (context.FindRow(name: attribute) ?? throw Invalid(detail: $"attribute '{attribute}' names no state row"));

                if (
                    (attributeRow.Kind is not (CellKind.Int or CellKind.Fixed)) ||
                    (attributeRow.EffectiveDomain is not StateDomain.KeysOf attributeKeysOf) ||
                    (attributeKeysOf.Row.Value != zone.Row.Value)
                ) {
                    throw Invalid(detail: $"attribute '{attribute}' must be a numeric row keyed over token domain '{zone.Row}'");
                }

                attributeOrdinal = ResolveRowOrdinal(
                    context: context,
                    name: attribute
                );
                kind = attributeRow.Kind;
            } else {
                if (
                    ((live is null) && !row!.IsKeyed && (domain is not StateDomain.Ring)) ||
                    (patternRow.Attribute is not null)
                ) {
                    throw Invalid(detail: $"'{tokens[2]}' must be a keyed or history row read without an attribute");
                }

                kind = ((rowKind == CellKind.Bool)
                    ? CellKind.Int
                    : rowKind
                );
            }
        }

        if (kind != patternRow.Kind) {
            throw Invalid(detail: $"pattern '{patternRow.Name}' reads kind={patternRow.Kind} but the source word is kind={kind}");
        }

        return new ResolvedOperand(
            describe: name,
            operand: new PatternOperand(
                attributeOrdinal: attributeOrdinal,
                board: board,
                key: literalKey,
                keyFrom: keyFrom,
                matchFacet: facet,
                occurrence: occurrence,
                pattern: compiledPattern!,
                rowFrom: live,
                rowOrdinal: rowOrdinal,
                tokenExpression: null
            )
        );
    }
    private static PatternRow? FindPatternRow(RuleCompileContext context, string name) {
        foreach (var candidate in context.Patterns) {
            if (
                (candidate is not null) &&
                (candidate.Name.Value == name)
            ) {
                return candidate;
            }
        }

        return null;
    }
}
