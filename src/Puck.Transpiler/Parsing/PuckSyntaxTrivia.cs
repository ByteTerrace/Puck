using Puck.Transpiler.Ast;

namespace Puck.Transpiler.Parsing;

/// <summary>Hangs a source's comments, blank lines, and line breaks on the syntax nodes that own them.</summary>
/// <remarks>Reads the gaps between the spans the parser already recorded, so the grammar itself carries no trivia
/// bookkeeping. A node's recorded length may run past its last content character, because an expression reader
/// stops only after skipping whatever follows it; the walk therefore trims each span forward to its last content
/// character rather than trusting the length.</remarks>
public static class PuckSyntaxTrivia {
    /// <summary>Returns <paramref name="document"/> with the trivia of <paramref name="source"/> attached to it.</summary>
    /// <param name="document">The parsed document.</param>
    /// <param name="source">The source text the document was parsed from.</param>
    /// <returns>The document, with every node carrying the trivia written around it.</returns>
    public static DocumentNode Attach(DocumentNode document, string source) {
        ArgumentNullException.ThrowIfNull(argument: document);
        ArgumentNullException.ThrowIfNull(argument: source);

        return Attach(document, new SourceLexemes.Index(source));
    }

    internal static DocumentNode Attach(DocumentNode document, SourceLexemes.Index tokens) => new Walk(tokens).Document(document);

    // A construct with a delimited body has an arm that reads the trivia around its items; every other node is
    // rebuilt from its children (SyntaxNode.MapChildren), so each child a node declares is reached.
    private sealed class Walk : ISyntaxMap {
        private readonly SourceLexemes.Index m_tokens;
        private readonly string m_source;

        // What the most recent `List` found on its container's opening-delimiter line, read right after that call.
        private string? m_opening;
        private int m_expressionDepth;
        private BodyTrivia m_body;

        private struct BodyTrivia(SyntaxTrivia trivia) {
            public SyntaxTrivia Trivia = trivia;
            public int Close = -1;
        }

        public Walk(SourceLexemes.Index tokens) {
            m_tokens = tokens;
            m_source = tokens.Source;
        }

        TNode ISyntaxMap.One<TNode>(SyntaxNode parent, TNode child) => ((TNode)Visit(node: child));
        TNode? ISyntaxMap.Optional<TNode>(SyntaxNode parent, TNode? child) where TNode : class => ((child is null) ? null : ((TNode)Visit(node: child)));
        IReadOnlyList<TNode> ISyntaxMap.Many<TNode>(SyntaxNode parent, IReadOnlyList<TNode> children) =>
            ((children.Count == 0) ? children : [.. children.Select(selector: child => ((TNode)Visit(node: child)))]);

        IReadOnlyList<TNode> ISyntaxMap.Body<TNode>(SyntaxNode parent, IReadOnlyList<TNode> children, SyntaxNode? after, bool alternate) {
            var frame = m_body;
            var start = after is null ? parent.Offset : Math.Max(parent.Offset, ContentEnd(after));
            var limit = ContentEnd(parent);
            int open;
            if (alternate && frame.Close >= 0) {
                var keyword = m_tokens.SkipTrivia(frame.Close + 1);
                open = m_tokens.SkipTrivia(NameEnd(keyword));
                if (open >= limit || m_source[open] != '{') { return MapItems(children); }
            } else {
                open = m_tokens.Find(start, limit, '{', skipGroups: true);
            }
            var close = MatchDelimiter(open);
            if (close < 0 || close >= limit) { return MapItems(children); }

            var (items, inner) = List(children, open + 1, close, item => (TNode)Visit(item));
            if (alternate) {
                frame.Trivia = frame.Trivia with { Alternate = [.. Header(frame.Close + 1, open), .. inner] };
            } else {
                frame.Trivia = frame.Trivia with { Header = Header(start, open), Inner = inner, Opening = m_opening };
                frame.Close = close;
            }
            m_body = frame;
            return items;
        }

        private IReadOnlyList<TNode> MapItems<TNode>(IReadOnlyList<TNode> children) where TNode : SyntaxNode =>
            children.Count == 0 ? children : [.. children.Select(child => (TNode)Visit(child))];

        private SyntaxNode Visit(SyntaxNode node) => (node switch {
            StatementNode statement => VisitStatement(statement: statement),
            ExpressionNode expression => VisitExpression(expression: expression),
            StateModifierNode modifier => VisitModifier(modifier: modifier),
            _ => node.MapChildren(map: this),
        });
        private int ContentEnd(SyntaxNode node) {
            if (node is ExpressionNode { Group: { } group }) { return group.Close + 1; }
            return UngroupedEnd(node);
        }

        private int UngroupedEnd(SyntaxNode node) {
            var span = SourceLexemes.ContentSpan(m_source, node.Span, m_tokens);
            return span.Offset + span.Length;
        }

        private static int ContentStart(ExpressionNode expression, bool grouped = true) {
            while (true) {
                if (grouped && expression.Group is { } group) { return group.Open; }
                var first = expression switch {
                    BinaryExpressionNode binary => binary.Left,
                    ChainExpressionNode chain => chain.Operands[0],
                    ConditionalExpressionNode conditional => conditional.Condition,
                    IndexExpressionNode index => index.Target,
                    MemberAccessExpressionNode member => member.Target,
                    RangeExpressionNode range => range.Start,
                    UnitAnnotationNode annotated => annotated.Value,
                    WithExpressionNode derived => derived.Base,
                    _ => null,
                };
                if (first is null) { return expression.Offset; }
                expression = first;
                grouped = true;
            }
        }

        private int FindNext(int from, char target, int limit = -1) =>
            m_tokens.Find(from, limit < 0 ? m_source.Length : limit, target);

        private int MatchDelimiter(int open) => m_tokens.Close(open);

        private IReadOnlyList<TriviaPiece> Comments(int start, int end) {
            if (start >= end) { return []; }
            List<TriviaPiece>? pieces = null;
            var previous = Math.Max(0, start);
            foreach (var token in m_tokens.QuotedAndComments(previous, Math.Min(end, m_source.Length))) {
                if (token.IsComment) {
                    (pieces ??= []).Add(new TriviaPiece(TriviaKind.Comment, m_source[token.Start..token.End].TrimEnd()) {
                        OnNewLine = m_tokens.HasLineBreak(previous, token.Start),
                    });
                }
                previous = token.End;
            }
            return pieces ?? (IReadOnlyList<TriviaPiece>)[];
        }

        private SyntaxTrivia TokenGaps(SyntaxTrivia trivia, int left, int right, string? symbol = null) {
            var token = m_tokens.SkipTrivia(left);
            var found = token < right && (symbol is null || m_source.AsSpan(token).StartsWith(symbol, StringComparison.Ordinal));
            var before = Comments(left, found ? token : right);
            var after = found ? Comments(token + (symbol?.Length ?? 1), right) : [];
            return before.Count == 0 && after.Count == 0 ? trivia : trivia with { BeforeToken = before, AfterToken = after };
        }

        private SyntaxTrivia TokenGaps(SyntaxTrivia trivia, int left, ExpressionNode right, string? symbol = null) =>
            TokenGaps(trivia, left, ContentStart(right), symbol);

        private static void AddTokenLink(ref Dictionary<int, SyntaxTrivia>? links, int index, SyntaxTrivia link) {
            if (!link.IsEmpty) { (links ??= [])[index] = link; }
        }

        private static SyntaxTrivia WithTokenLinks(SyntaxTrivia trivia, SyntaxTrivia first, SyntaxTrivia? second = null) {
            Dictionary<int, SyntaxTrivia>? links = null;
            AddTokenLink(ref links, 0, first);
            if (second is not null) { AddTokenLink(ref links, 1, second); }
            return links is null ? trivia : trivia with { TokenLinks = links };
        }

        private int NameEnd(int start) {
            var token = m_tokens.At(start);
            return token.Kind == SourceLexemes.Kind.None
                ? start + Puck.State.IdentifierSpelling.ScanName(m_source, start)
                : token.End;
        }

        private static void AddBlankLines(List<TriviaPiece> pieces, int count) {
            for (var index = 0; (index < count); index++) {
                pieces.Add(item: new TriviaPiece(Kind: TriviaKind.BlankLine, Text: string.Empty));
            }
        }
        // The comments and blank lines between two spans. A comment standing on the same line as the span that ended
        // just before it belongs to that span, so it prints where it was written rather than on a line of its own.
        private (string? SameLine, List<TriviaPiece> Pieces, bool Broke, bool Separated) ScanGap(int from, int to, bool allowSameLine) {
            var pieces = new List<TriviaPiece>();
            string? sameLine = null;
            var newlines = 0;
            var broke = false;
            var separated = false;
            var content = false;
            var index = Math.Max(
                val1: 0,
                val2: from
            );
            var end = Math.Min(
                val1: to,
                val2: m_source.Length
            );

            while (index < end) {
                var character = m_source[index];

                if (character == '\n') { broke = true; newlines++; index++; continue; }
                if (char.IsWhiteSpace(c: character)) { index++; continue; }

                var token = m_tokens.At(index);
                var lexeme = token.End;

                if (lexeme <= index) {
                    separated |= character is ',' or ';';
                    content |= character is not (',' or ';');
                    newlines = 0;
                    index++;

                    continue;
                }
                if (!token.IsComment) { content = true; newlines = 0; index = lexeme; continue; }

                var text = m_source[index..Math.Min(
                    val1: lexeme,
                    val2: end
                )].TrimEnd();

                if (
                    allowSameLine &&
                    (newlines == 0) &&
                    !content &&
                    (sameLine is null) &&
                    (pieces.Count == 0)
                ) {
                    sameLine = text;
                } else {
                    AddBlankLines(
                        count: (newlines - 1),
                        pieces: pieces
                    );
                    pieces.Add(item: new TriviaPiece(Kind: TriviaKind.Comment, Text: text));
                }
                newlines = 0;
                index = lexeme;
            }
            AddBlankLines(
                count: (newlines - 1),
                pieces: pieces
            );

            return (sameLine, pieces, broke, separated);
        }
        private (IReadOnlyList<T> Items, IReadOnlyList<TriviaPiece> Inner) List<T>(IReadOnlyList<T> items, int bodyStart, int bodyEnd, Func<T, T> visit) where T : SyntaxNode {
            var result = new List<T>(capacity: items.Count);
            var cursor = bodyStart;

            m_opening = null;

            string? opening = null;
            var parsed = m_tokens.Lists.GetValueOrDefault(bodyStart - 1);
            var ranges = parsed?.Items.Count == items.Count ? parsed.Items : null;
            bodyEnd = parsed?.Close ?? bodyEnd;

            foreach (var item in items) {
                var gap = ScanGap(
                    allowSameLine: true,
                    from: cursor,
                    to: Math.Max(
                        val1: cursor,
                        val2: ranges?[result.Count].Start ?? item.Offset
                    )
                );

                if (gap.SameLine is not null) {
                    if (result.Count > 0) {
                        result[^1] = ((T)result[^1].WithTrivia(trivia: (result[^1].Trivia with { Trailing = gap.SameLine })));
                    } else { opening = gap.SameLine; }
                }
                if (result.Count > 0) {
                    result[^1] = ((T)result[^1].WithTrivia(trivia: (result[^1].Trivia with { Separated = ranges?[result.Count - 1].HasSeparator ?? gap.Separated })));
                }

                var visited = visit(arg: item);

                result.Add(item: ((T)visited.WithTrivia(trivia: (visited.Trivia with { Leading = gap.Pieces, OnNewLine = gap.Broke }))));
                cursor = Math.Max(
                    val1: cursor,
                    val2: ranges?[result.Count - 1].End ?? ContentEnd(node: item)
                );
            }

            var tail = ScanGap(
                allowSameLine: (result.Count > 0),
                from: cursor,
                to: Math.Max(
                    val1: cursor,
                    val2: bodyEnd
                )
            );

            if (tail.SameLine is not null) {
                if (result.Count > 0) {
                    result[^1] = ((T)result[^1].WithTrivia(trivia: (result[^1].Trivia with { Trailing = tail.SameLine })));
                } else { opening = tail.SameLine; }
            }
            if (result.Count > 0) {
                result[^1] = ((T)result[^1].WithTrivia(trivia: (result[^1].Trivia with { Separated = ranges?[^1].HasSeparator ?? tail.Separated })));
            }
            m_opening = opening;

            return (result, tail.Pieces);
        }
        // One of a test's three blocks: its leading trivia read from the gap since the previous block, its items'
        // own, and the trivia standing before its closing brace. `cursor` advances past the block's close so the
        // next block's leading trivia starts where this one ended.
        private TBlock? TestBlock<TBlock, TItem>(TBlock? block, IReadOnlyList<TItem>? items, ref int cursor, Func<TBlock, IReadOnlyList<TItem>, IReadOnlyList<TriviaPiece>, TBlock> rebuild)
            where TBlock : SyntaxNode
            where TItem : SyntaxNode {
            if ((block is null) || (items is null)) {
                return block;
            }

            var leading = ScanGap(
                allowSameLine: false,
                from: cursor,
                to: Math.Max(
                val1: cursor,
                val2: block.Offset
            )
            );
            var open = FindNext(
                from: block.Offset,
                limit: ContentEnd(node: block),
                target: '{'
            );
            var close = MatchDelimiter(open: open);

            if ((open < 0) || (close < 0)) {
                return block;
            }

            var (walked, inner) = List(
                bodyEnd: close,
                bodyStart: (open + 1),
                items: items,
                visit: TestItem
            );

            cursor = (close + 1);

            return ((TBlock)rebuild(
                arg1: block,
                arg2: walked,
                arg3: inner
            ).WithTrivia(trivia: (block.Trivia with { Leading = leading.Pieces, Opening = m_opening })));
        }
        // A world block standing among a test block's own lines: its inner lines are walked here, so a comment or a
        // blank-line run inside one keeps its place the way one outside it does.
        private TItem TestItem<TItem>(TItem item) where TItem : SyntaxNode => (item switch {
            TestGivenWorldNode addressed => ((TItem)((SyntaxNode)TestWorldBlock(
                block: addressed,
                items: addressed.Cells,
                rebuild: static (block, cells, inner) => (block with { Cells = cells, Trivia = (block.Trivia with { Inner = inner }) })
            ))),
            TestWhenWorldNode addressed => ((TItem)((SyntaxNode)TestWorldBlock(
                block: addressed,
                items: addressed.Steps,
                rebuild: static (block, steps, inner) => (block with { Steps = steps, Trivia = (block.Trivia with { Inner = inner }) })
            ))),
            TestExpectWorldNode addressed => ((TItem)((SyntaxNode)TestWorldBlock(
                block: addressed,
                items: addressed.Expectations,
                rebuild: static (block, expectations, inner) => (block with { Expectations = expectations, Trivia = (block.Trivia with { Inner = inner }) })
            ))),
            // A loop's body holds the same entries as the block it stands in, so its own are walked the same way.
            TestGivenForNode loop => ((TItem)((SyntaxNode)TestWorldBlock(
                block: loop,
                from: (loop.Sequence.Offset + loop.Sequence.Length),
                items: loop.Body,
                rebuild: static (block, body, inner) => (block with { Body = body, Trivia = (block.Trivia with { Inner = inner }) }),
                visit: TestItem
            ))),
            TestWhenLoopNode loop => ((TItem)((SyntaxNode)TestWorldBlock(
                block: loop,
                from: (loop.Sequence.Offset + loop.Sequence.Length),
                items: loop.Body,
                rebuild: static (block, body, inner) => (block with { Body = body, Trivia = (block.Trivia with { Inner = inner }) }),
                visit: TestItem
            ))),
            TestExpectForNode loop => ((TItem)((SyntaxNode)TestWorldBlock(
                block: loop,
                from: (loop.Sequence.Offset + loop.Sequence.Length),
                items: loop.Body,
                rebuild: static (block, body, inner) => (block with { Body = body, Trivia = (block.Trivia with { Inner = inner }) }),
                visit: TestItem
            ))),
            _ => item,
        });
        private TBlock TestWorldBlock<TBlock, TItem>(TBlock block, IReadOnlyList<TItem> items, Func<TBlock, IReadOnlyList<TItem>, IReadOnlyList<TriviaPiece>, TBlock> rebuild, int from = -1, Func<TItem, TItem>? visit = null)
            where TBlock : SyntaxNode
            where TItem : SyntaxNode {
            var open = FindNext(
                from: ((from < 0) ? block.Offset : from),
                limit: ContentEnd(node: block),
                target: '{'
            );
            var close = MatchDelimiter(open: open);

            if ((open < 0) || (close < 0)) {
                return block;
            }

            var (walked, inner) = List(
                bodyEnd: close,
                bodyStart: (open + 1),
                items: items,
                visit: (visit ?? (static item => item))
            );
            // The enclosing List reads m_opening only after its own last visit, so the nested read has to happen
            // here, while it still holds this block's own opening comment.
            var opening = m_opening;

            return ((TBlock)rebuild(
                arg1: block,
                arg2: walked,
                arg3: inner
            ).WithTrivia(trivia: (block.Trivia with { Opening = opening })));
        }
        // The comments standing inside a construct's own header, between its first token and its opening brace.
        private IReadOnlyList<TriviaPiece> Header(int from, int open) => ((open <= from)
            ? []
            : ScanGap(
                allowSameLine: false,
                from: from,
                to: open
            ).Pieces
        );


        public DocumentNode Document(DocumentNode document) {
            var headerEnd = 0;
            var headerStart = m_source.Length;
            var header = false;

            if (
                (document.Schema is not null) &&
                (document.SchemaSpan.Length > 0)
            ) {
                headerStart = Math.Min(
                    val1: headerStart,
                    val2: document.SchemaSpan.Offset
                );
                headerEnd = Math.Max(
                    val1: headerEnd,
                    val2: (document.SchemaSpan.Offset + document.SchemaSpan.Length)
                );
                header = true;
            }
            if (document.Statements.Count > 0) {
                headerStart = Math.Min(
                    val1: headerStart,
                    val2: document.Statements[0].Offset
                );
            }

            var leading = ScanGap(
                allowSameLine: false,
                from: 0,
                to: headerStart
            );

            var (statements, inner) = List(
                bodyEnd: m_source.Length,
                bodyStart: (header
                ? headerEnd
                : headerStart),
                items: document.Statements,
                visit: VisitStatement
            );

            return (document with {
                Statements = statements,
                Trivia = new SyntaxTrivia {
                    Inner = [.. inner.Where(predicate: static piece => (piece.Kind == TriviaKind.Comment))],
                    Leading = leading.Pieces,
                },
            });
        }
        public StatementNode VisitStatement(StatementNode statement) {
            switch (statement) {
                case LetNode { Value: not FunctionExpressionNode } let: {
                        var name = m_tokens.SkipTrivia(let.Offset + "let".Length);
                        return let with {
                            Value = VisitExpression(let.Value),
                            Trivia = WithTokenLinks(let.Trivia with { AfterToken = Comments(let.Offset + "let".Length, name) },
                                TokenGaps(SyntaxTrivia.None, NameEnd(name), let.Value)),
                        };
                    }
                case PropertyNode property: {
                        // A computed name ends where its interpolation does, or at the bracket closing its expression.
                        var nameEnd = property.NameExpression switch {
                            null => NameEnd(property.Offset),
                            InterpolatedStringNode interpolation => (interpolation.Offset + interpolation.Length),
                            { } computed => (FindNext(computed.Offset + computed.Length, ']') + 1),
                        };

                        return property with {
                            NameExpression = ((property.NameExpression is { } name) ? VisitExpression(name) : null),
                            Value = VisitExpression(property.Value),
                            Trivia = TokenGaps(property.Trivia, nameEnd, property.Value),
                        };
                    }
                case TemplateNode template: {
                        var open = FindNext(template.Offset, '(');
                        var close = MatchDelimiter(open);
                        if (close < 0) { return (StatementNode)template.MapChildren(this); }
                        var first = m_tokens.SkipTrivia(NameEnd(template.Offset));
                        var name = template.IsShade || template.IsRuleBody ? m_tokens.SkipTrivia(NameEnd(first)) : first;
                        var body = (BlockNode)VisitStatement(template.Body);
                        var (parameters, inner) = List(template.Parameters, open + 1, close, VisitParameter);
                        return template with {
                            Parameters = parameters,
                            Body = body,
                            Trivia = template.Trivia with {
                                Header = Comments(template.Offset, name),
                                BeforeToken = Comments(NameEnd(name), open),
                                AfterToken = Comments(close + 1, body.Offset),
                                Inner = inner,
                                Opening = m_opening,
                            },
                        };
                    }

                case TestDeclarationNode declaration: {
                        var open = FindNext(
                            from: declaration.Offset,
                            limit: ContentEnd(node: declaration),
                            target: '{'
                        );
                        var close = MatchDelimiter(open: open);

                        if ((open < 0) || (close < 0)) {
                            return declaration;
                        }

                        var cursor = (open + 1);
                        var given = TestBlock(
                            block: declaration.Given,
                            cursor: ref cursor,
                            items: declaration.Given?.Cells,
                            rebuild: static (block, cells, inner) => (block with {
                                Cells = cells,
                                Trivia = (block.Trivia with { Inner = inner }),
                            })
                        );
                        var when = TestBlock(
                            block: declaration.When,
                            cursor: ref cursor,
                            items: declaration.When?.Steps,
                            rebuild: static (block, steps, inner) => (block with {
                                Steps = steps,
                                Trivia = (block.Trivia with { Inner = inner }),
                            })
                        );
                        var expect = TestBlock(
                            block: declaration.Expect,
                            cursor: ref cursor,
                            items: declaration.Expect?.Expectations,
                            rebuild: static (block, expectations, inner) => (block with {
                                Expectations = expectations,
                                Trivia = (block.Trivia with { Inner = inner }),
                            })
                        );

                        return (declaration with {
                            Expect = expect,
                            Given = given,
                            Trivia = (declaration.Trivia with {
                                Header = Header(
                                from: (declaration.Offset + "test".Length),
                                open: open
                            ),
                                Inner = ScanGap(
                                allowSameLine: false,
                                from: cursor,
                                to: Math.Max(
                                val1: cursor,
                                val2: close
                            )
                            ).Pieces,
                            }),
                            When = when,
                        });
                    }

                default: {
                        var previous = m_body;
                        m_body = new BodyTrivia(statement.Trivia);
                        try {
                            var mapped = (StatementNode)statement.MapChildren(this);
                            return ReferenceEquals(mapped.Trivia, m_body.Trivia)
                                ? mapped
                                : (StatementNode)mapped.WithTrivia(m_body.Trivia);
                        } finally {
                            m_body = previous;
                        }
                    }
            }
        }

        private StateModifierNode VisitModifier(StateModifierNode modifier) =>
            (modifier with { Arguments = VisitArguments(arguments: modifier.Arguments, limit: ContentEnd(node: modifier), openFrom: modifier.Offset) });
        private ArgumentNode VisitArgument(ArgumentNode argument) => argument with {
            Value = VisitExpression(argument.Value),
            Trivia = argument.Name is null ? argument.Trivia : TokenGaps(argument.Trivia, NameEnd(argument.Offset), argument.Value, ":"),
        };

        private TemplateParameterNode VisitParameter(TemplateParameterNode parameter) => parameter with {
            DefaultValue = VisitOptional(parameter.DefaultValue),
            Trivia = parameter.Trivia with {
                Header = Comments(parameter.Offset, parameter.DefaultValue?.Offset ?? ContentEnd(parameter)),
            },
        };

        private IReadOnlyList<ArgumentNode> VisitArguments(IReadOnlyList<ArgumentNode> arguments, int openFrom, int limit) {
            var open = FindNext(
                from: openFrom,
                limit: limit,
                target: '('
            );
            var close = MatchDelimiter(open: open);

            if (
                (arguments.Count == 0) ||
                (open < 0) ||
                (close < 0)
            ) {
                return [.. arguments.Select(selector: argument => (argument with { Value = VisitExpression(expression: argument.Value) }))];
            }

            var (visited, _) = List(
                bodyEnd: close,
                bodyStart: (open + 1),
                items: arguments,
                visit: VisitArgument
            );

            return visited;
        }
        private ExpressionNode? VisitOptional(ExpressionNode? expression) => ((expression is null)
            ? null
            : VisitExpression(expression: expression)
        );

        public ExpressionNode VisitExpression(ExpressionNode expression) {
            if (m_expressionDepth >= Puck.State.ExpressionSpelling.MaxNesting) {
                throw PuckParser.ExpressionNestingLimit(expression.Offset, expression.Line, expression.Column);
            }
            ++m_expressionDepth;
            try {
                var visited = VisitExpressionCore(expression);
                if (expression.Group is not { } group) { return visited; }
                var opening = Comments(group.Open + 1, ContentStart(expression, grouped: false));
                var closing = Comments(UngroupedEnd(expression), group.Close);
                return opening.Count == 0 && closing.Count == 0 ? visited :
                    (ExpressionNode)visited.WithTrivia(visited.Trivia with {
                        Group = new SyntaxTrivia { BeforeToken = opening, AfterToken = closing },
                    });
            } finally {
                --m_expressionDepth;
            }
        }

        private ExpressionNode VisitExpressionCore(ExpressionNode expression) {
            switch (expression) {
                case ArrayExpressionNode array: {
                        var close = MatchDelimiter(open: array.Offset);

                        var (elements, inner) = ((close < 0)
                            ? (((IReadOnlyList<ExpressionNode>)[.. array.Elements.Select(selector: VisitExpression)]), ((IReadOnlyList<TriviaPiece>)[]))
                            : List(
                                bodyEnd: close,
                                bodyStart: (array.Offset + 1),
                                items: array.Elements,
                                visit: VisitExpression
                            )
                        );

                        return (array with {
                            Elements = elements,
                            Trivia = (array.Trivia with { Inner = inner, MultiLine = SpansLines(node: array), Opening = m_opening }),
                        });
                    }
                case ObjectExpressionNode @object: {
                        var close = MatchDelimiter(open: @object.Offset);

                        var (properties, inner) = ((close < 0)
                            ? (((IReadOnlyList<PropertyNode>)[.. @object.Properties.Select(selector: property => ((PropertyNode)VisitStatement(statement: property)))]), ((IReadOnlyList<TriviaPiece>)[]))
                            : List(
                                bodyEnd: close,
                                bodyStart: (@object.Offset + 1),
                                items: @object.Properties,
                                visit: property => ((PropertyNode)VisitStatement(statement: property))
                            )
                        );

                        return (@object with {
                            Properties = properties,
                            Trivia = (@object.Trivia with { Inner = inner, MultiLine = SpansLines(node: @object), Opening = m_opening }),
                        });
                    }
                case CallExpressionNode call: {
                        var open = FindNext(call.Offset, '(', ContentEnd(call));
                        var close = MatchDelimiter(open);
                        if (close < 0) { return (ExpressionNode)call.MapChildren(this); }
                        var (arguments, inner) = List(call.Arguments, open + 1, close, VisitArgument);
                        return (call with {
                            Arguments = arguments,
                            Trivia = call.Trivia with { Inner = inner, Opening = m_opening, MultiLine = SpansLines(call), BeforeToken = Comments(call.Offset, open) },
                        });
                    }
                case FunctionExpressionNode function: {
                        var body = VisitExpression(function.Body);
                        var name = m_tokens.SkipTrivia(NameEnd(function.Offset));
                        var open = FindNext(NameEnd(name), '(', body.Offset);
                        var close = MatchDelimiter(open);
                        if (close < 0) { return function with { Body = body }; }
                        var bodyStart = ContentStart(body);
                        var equals = FindNext(close + 1, '=', bodyStart);
                        var (parameters, inner) = List(function.Parameters, open + 1, close, VisitParameter);
                        return function with {
                            Parameters = parameters,
                            Body = body,
                            Trivia = WithTokenLinks(function.Trivia with {
                                Header = Comments(function.Offset, name),
                                BeforeToken = Comments(NameEnd(name), open),
                                Inner = inner,
                                Opening = m_opening,
                            }, new SyntaxTrivia {
                                BeforeToken = Comments(close + 1, equals < 0 ? bodyStart : equals),
                                AfterToken = equals < 0 ? [] : Comments(equals + 1, bodyStart),
                            }),
                        };
                    }
                case LambdaExpressionNode lambda: {
                        var body = VisitExpression(lambda.Body);
                        var open = lambda.Offset < m_source.Length && m_source[lambda.Offset] == '(' ? lambda.Offset : -1;
                        var close = MatchDelimiter(open);
                        var headEnd = close < 0 ? NameEnd(lambda.Offset) : close + 1;
                        var arrow = m_tokens.SkipTrivia(headEnd);
                        return lambda with {
                            Body = body,
                            Trivia = lambda.Trivia with {
                                Header = close < 0 ? [] : Comments(open + 1, close),
                                BeforeToken = Comments(headEnd, arrow),
                                AfterToken = Comments(arrow + 2, ContentStart(body)),
                            },
                        };
                    }
                case BinaryExpressionNode binary:
                    return binary with {
                        Left = VisitExpression(binary.Left),
                        Right = VisitExpression(binary.Right),
                        Trivia = TokenGaps(binary.Trivia, ContentEnd(binary.Left), binary.Right, binary.Operator),
                    };
                case LetExpressionNode let: {
                        var name = m_tokens.SkipTrivia(let.Offset + "let".Length);
                        return let with {
                            Value = VisitExpression(let.Value),
                            Body = VisitExpression(let.Body),
                            Trivia = WithTokenLinks(let.Trivia with { AfterToken = Comments(let.Offset + "let".Length, name) },
                                TokenGaps(SyntaxTrivia.None, NameEnd(name), let.Value, "="),
                                TokenGaps(SyntaxTrivia.None, ContentEnd(let.Value), let.Body, "in")),
                        };
                    }
                case ConditionalExpressionNode conditional:
                    return conditional with {
                        Condition = VisitExpression(conditional.Condition),
                        WhenTrue = VisitExpression(conditional.WhenTrue),
                        WhenFalse = VisitExpression(conditional.WhenFalse),
                        Trivia = WithTokenLinks(conditional.Trivia,
                            TokenGaps(SyntaxTrivia.None, ContentEnd(conditional.Condition), conditional.WhenTrue, "?"),
                            TokenGaps(SyntaxTrivia.None, ContentEnd(conditional.WhenTrue), conditional.WhenFalse, ":")),
                    };
                // A run's operands are its children at one depth, each operator's comments its own link.
                case ChainExpressionNode chain: {
                        var operands = new ExpressionNode[chain.Operands.Count];
                        Dictionary<int, SyntaxTrivia>? links = null;

                        for (var index = 0; (index < operands.Length); index++) {
                            operands[index] = VisitExpression(chain.Operands[index]);
                        }
                        for (var index = 0; index < chain.Operators.Count; index++) {
                            AddTokenLink(ref links, index, TokenGaps(chain.Trivia.TokenLink(index), ContentEnd(chain.Operands[index]), chain.Operands[index + 1], chain.Operators[index]));
                        }
                        return chain with { Operands = operands, Trivia = links is null ? chain.Trivia : chain.Trivia with { TokenLinks = links } };
                    }
                case MemberAccessExpressionNode access:
                    return access with {
                        Target = VisitExpression(access.Target),
                        Trivia = TokenGaps(access.Trivia, ContentEnd(access.Target), ContentEnd(access), "."),
                    };
                case IndexExpressionNode index: {
                        var open = ContentEnd(index.Target);
                        return index with {
                            Target = VisitExpression(index.Target),
                            Index = VisitExpression(index.Index),
                            Trivia = index.Trivia with {
                                BeforeToken = Comments(open + 1, ContentStart(index.Index)),
                                AfterToken = Comments(ContentEnd(index.Index), UngroupedEnd(index) - 1),
                            },
                        };
                    }
                case RangeExpressionNode range:
                    return range with {
                        Start = VisitOptional(range.Start),
                        End = VisitOptional(range.End),
                        Trivia = TokenGaps(range.Trivia, range.Start is { } start ? ContentEnd(start) : range.Offset,
                            range.End is { } end ? ContentStart(end) : UngroupedEnd(range), ".."),
                    };
                case WithExpressionNode derived:
                    return derived with {
                        Base = VisitExpression(derived.Base),
                        Overrides = VisitExpression(derived.Overrides),
                        Trivia = TokenGaps(derived.Trivia, ContentEnd(derived.Base), derived.Overrides, "with"),
                    };
                case UnaryExpressionNode unary:
                    return unary with {
                        Operand = VisitExpression(unary.Operand),
                        Trivia = unary.Trivia with {
                            AfterToken = Comments(unary.Offset + unary.Operator.Length, ContentStart(unary.Operand)),
                        },
                    };
                case PrefixChainExpressionNode prefixes: {
                        Dictionary<int, SyntaxTrivia>? links = null;
                        var prefixStart = prefixes.Offset;
                        for (var index = 0; index < prefixes.Count; index++) {
                            var prefixEnd = prefixStart + prefixes.Operator.Length;
                            prefixStart = m_tokens.SkipTrivia(prefixEnd);
                            var comments = Comments(prefixEnd, prefixStart);
                            if (comments.Count > 0) { AddTokenLink(ref links, index, new SyntaxTrivia { AfterToken = comments }); }
                        }
                        return prefixes with { Operand = VisitExpression(prefixes.Operand), Trivia = links is null ? prefixes.Trivia : prefixes.Trivia with { TokenLinks = links } };
                    }
                case AssetExpressionNode asset:
                    return asset with {
                        Trivia = asset.Trivia with { AfterToken = Comments(asset.Offset + "asset".Length, UngroupedEnd(asset)) },
                    };
                case InterpolatedStringNode interpolated: {
                        var ranges = m_tokens.At(interpolated.Offset).Segments;
                        if (ranges is null) { return interpolated; }
                        return interpolated with {
                            Segments = [.. interpolated.Segments.Zip(ranges, (part, range) => part is InterpolationSegment.Hole hole
                                ? hole with { Expression = VisitHole(hole.Expression, range) }
                                : part)],
                        };
                    }
                case ForExpressionNode loop: {
                        var sequence = VisitExpression(expression: loop.Sequence);
                        var open = FindNext(
                            from: ContentEnd(node: loop.Sequence),
                            limit: ContentEnd(node: loop),
                            target: '{'
                        );
                        var close = ((open < 0) ? -1 : MatchDelimiter(open: open));
                        var keywordEnd = loop.Offset + "for".Length;
                        var binder = m_tokens.SkipTrivia(keywordEnd);
                        var binders = m_tokens.Lists.GetValueOrDefault(binder);
                        var binderEnd = binders is null ? NameEnd(binder) : binders.Close + 1;
                        var binderTrivia = new SyntaxTrivia {
                            Leading = Comments(keywordEnd, binder),
                            BeforeToken = binders is null ? [] : Comments(binder + 1, binders.Items[0].Start),
                            AfterToken = binders is null ? [] : Comments(binders.Items[^1].End, binders.Close),
                        };
                        var separator = binders is { Items: [var item, var index] }
                            ? TokenGaps(SyntaxTrivia.None, item.End, index.Start, ",")
                            : null;
                        var trivia = WithTokenLinks(TokenGaps(loop.Trivia with {
                            Header = Comments(ContentEnd(loop.Sequence), open),
                        }, binderEnd, loop.Sequence, "in"), binderTrivia, separator);

                        if (close < 0) {
                            return (loop with {
                                Bindings = [.. loop.Bindings.Select(selector: binding => ((LetNode)VisitStatement(statement: binding)))],
                                Body = [.. loop.Body.Select(selector: VisitExpression)],
                                Sequence = sequence,
                                Trivia = (trivia with { MultiLine = SpansLines(node: loop) }),
                            });
                        }

                        var combined = new List<SyntaxNode>(capacity: (loop.Bindings.Count + loop.Body.Count));

                        combined.AddRange(collection: loop.Bindings);
                        combined.AddRange(collection: loop.Body);

                        var (visited, inner) = List(
                            bodyEnd: close,
                            bodyStart: (open + 1),
                            items: combined,
                            visit: node => ((node is StatementNode stmt) ? ((SyntaxNode)VisitStatement(statement: stmt)) : VisitExpression(expression: ((ExpressionNode)node)))
                        );

                        return (loop with {
                            Bindings = [.. visited.Take(count: loop.Bindings.Count).Cast<LetNode>()],
                            Body = [.. visited.Skip(count: loop.Bindings.Count).Cast<ExpressionNode>()],
                            Sequence = sequence,
                            Trivia = (trivia with { Inner = inner, MultiLine = SpansLines(node: loop), Opening = m_opening }),
                        });
                    }
                // Operand text carries its comments verbatim.
                case OperandExpressionNode: {
                        return expression;
                    }
                default: {
                        return ((ExpressionNode)expression.MapChildren(map: this));
                    }
            }
        }
        private ExpressionNode VisitHole(ExpressionNode expression, SourceLexemes.Segment range) {
            var visited = VisitExpression(expression);
            return (ExpressionNode)visited.WithTrivia(visited.Trivia with {
                Leading = Comments(range.Start + 1, ContentStart(expression)),
                Alternate = Comments(ContentEnd(expression), range.End - 1),
            });
        }
        private bool SpansLines(SyntaxNode node) {
            var start = Math.Clamp(
                max: m_source.Length,
                min: 0,
                value: node.Offset
            );
            var end = Math.Clamp(
                max: m_source.Length,
                min: start,
                value: ContentEnd(node: node)
            );

            return (m_source.AsSpan(
                length: (end - start),
                start: start
            ).IndexOf(value: '\n') >= 0);
        }
    }
}
