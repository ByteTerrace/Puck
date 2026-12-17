using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Documents;
using Puck.Abstractions.Gpu;
using Puck.Commands;

namespace Puck.World;

/// <summary>
/// The <c>world.counters</c> readout: every <see cref="IWorkCounterSource"/> the World registered, the GPU work of
/// every render node on the host's <see cref="IGpuWorkRegistry"/>, and whether reading them allocates. A source is
/// discovered by being registered; the verb knows none of them by name. The text form prints one section per source,
/// sorted by name with the <c>allocation</c> and <c>gpu</c> sections: the source's name, then one
/// <c>&lt;kind&gt; &lt;value&gt;</c> line per kind (<see cref="WorkCounterReport"/>). The GPU nodes form the
/// <c>gpu</c> section: its header carries the device's identity (<see cref="GpuDeviceIdentity.AppendFields"/>) and, once the device is up, a <c>capabilities</c> line (<see cref="GpuDeviceCapabilities.AppendFields"/>), then
/// each node's <c>node &lt;name&gt; work …</c> lines (<see cref="GpuWorkReport"/>). A host with no renderer has no
/// <c>gpu</c> section. The <c>allocation</c> section measures the <see cref="ReadWindow"/> window — one read of every
/// registered count and every node's newest completed submission, into storage the verb keeps — with
/// <see cref="AllocationWindow.Measure"/>, and prints the host's GC mode and the fewest bytes a run of it allocated.
/// <para>
/// The <c>gpu</c> section narrows with <c>node &lt;name&gt;</c>, <c>pass &lt;label&gt;</c>,
/// <c>counter &lt;prefix&gt;</c> and <c>summary</c> (<see cref="GpuWorkSelection"/>). A text <c>gpu</c> section whose
/// lines would pass <see cref="GpuTextBudget"/> characters prints the <c>summary</c> form under a note saying so; the
/// JSON form is never replaced. The text form also folds the nodes, passes and rows that did nothing into one count
/// line (<see cref="IdleFold"/>) unless the query says <c>all</c> or names a node; the JSON form never folds.
/// </para>
/// </summary>
/// <param name="sources">Every counter source registered in the World.</param>
/// <param name="gpu">The render nodes' registry, or <see langword="null"/> when the host composed no renderer.</param>
/// <param name="measurement">The World's measurement state, read at a window's mark and at its <c>since</c> to stamp the
/// window's provenance (<see cref="Puck.Hosting.ReadingProvenance"/>); <see langword="null"/> when the host registers none.</param>
public sealed class WorldCountersCommandModule(IEnumerable<IWorkCounterSource> sources, IGpuWorkRegistry? gpu = null, Func<IMeasurementState?>? measurement = null) : ICommandModule {
    /// <summary>The name of the section the allocation reading forms, and the filter that selects it.</summary>
    public const string AllocationSection = WorkCounterReport.AllocationSection;
    /// <summary>The name of the section the GPU nodes form, and the filter that selects it.</summary>
    public const string GpuSection = GpuWorkReport.Section;
    /// <summary>The most characters the node lines of a text <c>gpu</c> section hold before the section prints its
    /// summary form instead: far under the 1 MiB an MCP result carries, and a few tens of thousands of tokens.</summary>
    public const int GpuTextBudget = 131072;
    /// <summary>The allocation window the <see cref="AllocationSection"/> reports: one read of every count the verb
    /// reports.</summary>
    public const string ReadWindow = "world.counters.read";

    private const string AllWord = IdleFold.AllWord;
    private const string ArmWord = "arm";
    private const string ClearPeaksWord = "clear-peaks";
    private const string CounterWord = "counter";
    private const string JsonFlag = "--json";
    private const string MarkWord = "mark";
    private const string NodeWord = "node";
    private const string PassWord = "pass";
    private const string SinceWord = "since";
    private const string SummaryWord = "summary";
    private const string TransfersWord = "transfers";
    private const string Form = "[<source-or-prefix>] [node <name>] [pass <label>] [counter <prefix>] [summary|transfers] [all] [--json]";
    private const string Verb = "world.counters";
    private static readonly CommandForms WorldCountersForms = CommandForms.Of(verb: "world.counters", Form, "[<source-or-prefix>] clear-peaks", "arm", "mark [--json]", "[<source-or-prefix>] since [--json]");

    private readonly IWorkCounterSource[] m_sources = [.. sources.OrderBy(
        comparer: StringComparer.Ordinal,
        keySelector: static source => source.Name
    )];
    // The storage the read window reads into, kept across readouts so the window measures the reads alone.
    private readonly List<GpuWorkNode> m_readNodes = [];
    private readonly GpuWorkSample m_readSample = new();

    private Action? m_readWindow;
    // The window `mark` opens and `since` reads: every source's and render node lifetime's counts, and each transfer
    // ledger's recorded work by its domain, with the first node name that reported it.
    private readonly WorkCounterWindow m_mark = new();
    // The reading window the mark opened, which stamps what `since` answers.
    private Puck.Hosting.ReadingWindow? m_markReading;
    private readonly Dictionary<long, (string Node, GpuTransferCounts Recorded)> m_markTransfers = [];

    // What the gpu section of one readout selects: the nodes by name, the passes by label, the counts by name prefix,
    // and whether it prints one summary line per node. A text readout folds the nodes and passes that did nothing into one
    // count line (IdleFold) unless the query asks for all of them or names a node, whose own lines are then the answer.
    private readonly record struct GpuQuery(string? Counter, string? Node, string? Pass, bool Summary, bool Transfers, bool All = false) {
        public IdleFold? Fold => ((All || (Node is not null) || Transfers) ? null : new IdleFold());
        public bool Narrows =>
            ((Counter is not null) || (Node is not null) || (Pass is not null) || Summary || Transfers);
        public GpuWorkSelection Selection => ((Pass is null)
            ? new GpuWorkSelection(counter: Counter)
            : GpuWorkSelection.ForPass(
                counter: Counter,
                label: Pass
            )
        );
    }

    private CommandResult Describe(WireArgs args) {
        string? counter = null;
        string? filter = null;
        string? node = null;
        string? pass = null;
        var all = false;
        var arm = false;
        var clearPeaks = false;
        var json = false;
        var mark = false;
        var since = false;
        var summary = false;
        var transfers = false;

        for (var index = 0; (index < args.Count); index++) {
            if (args.Is(
                index: index,
                value: JsonFlag
            )) {
                json = true;
            } else if (args.Is(index: index, value: AllWord)) {
                all = true;
            } else if (args.Is(index: index, value: ArmWord)) {
                arm = true;
            } else if (args.Is(index: index, value: MarkWord)) {
                mark = true;
            } else if (args.Is(index: index, value: SinceWord)) {
                since = true;
            } else if (args.Is(index: index, value: ClearPeaksWord)) {
                clearPeaks = true;
            } else if (args.Is(index: index, value: TransfersWord)) {
                transfers = true;
            } else if (args.Is(
                index: index,
                value: SummaryWord
            )) {
                summary = true;
            } else if (args.Is(
                index: index,
                value: NodeWord
            )) {
                if (!TakeValue(
                    args: args,
                    index: (index++),
                    value: ref node
                )) {
                    return WorldCountersForms.Refuse();
                }
            } else if (args.Is(
                index: index,
                value: PassWord
            )) {
                if (!TakeValue(
                    args: args,
                    index: (index++),
                    value: ref pass
                )) {
                    return WorldCountersForms.Refuse();
                }
            } else if (args.Is(
                index: index,
                value: CounterWord
            )) {
                if (!TakeValue(
                    args: args,
                    index: (index++),
                    value: ref counter
                )) {
                    return WorldCountersForms.Refuse();
                }
            } else if (filter is null) {
                var token = args[index];
                var equals = token.IndexOf(value: '=');

                if ((equals > 0) && (equals < (token.Length - 1)) &&
                    (token[..equals].Equals(other: NodeWord, comparisonType: StringComparison.OrdinalIgnoreCase) ||
                    token[..equals].Equals(other: PassWord, comparisonType: StringComparison.OrdinalIgnoreCase) ||
                    token[..equals].Equals(other: CounterWord, comparisonType: StringComparison.OrdinalIgnoreCase))) {
                    return WorldCountersForms.Refuse(got: token.ToString());
                }
                filter = token.ToString();
            } else {
                return WorldCountersForms.Refuse(got: args[index].ToString());
            }
        }

        var narrowed = (summary || transfers || (node is not null) || (pass is not null) || (counter is not null));

        if (mark || since) {
            return ((arm || clearPeaks || narrowed || all || (mark && since) || (mark && (filter is not null)))
                ? WorldCountersForms.Refuse()
                : (mark ? Mark(json: json) : Since(filter: filter, json: json)));
        }
        if (arm) {
            return ((clearPeaks || json || summary || transfers || all || (filter is not null) || (node is not null) || (pass is not null) || (counter is not null))
                ? WorldCountersForms.Refuse()
                : Arm());
        }
        if (clearPeaks) {
            return ((json || summary || transfers || all || (node is not null) || (pass is not null) || (counter is not null))
                ? WorldCountersForms.Refuse()
                : ClearPeaks(filter: filter));
        }

        var query = new GpuQuery(
            Counter: counter,
            Node: node,
            Pass: pass,
            Summary: summary,
            Transfers: transfers,
            All: all
        );

        if ((node is not null) || (pass is not null) || (counter is not null) || transfers) {
            if ((filter is not null) && !Selects(
                filter: filter,
                name: GpuSection
            )) {
                return CommandResult.Error(output: $"[{Verb}: node, pass, counter and summary select within the {GpuSection} section, not '{filter}']");
            }

            filter = GpuSection;
        }

        if (transfers && (summary || pass is not null || counter is not null)) {
            return CommandResult.Error(output: $"[{Verb}: transfers reports whole-ledger cumulative work; it takes node but not pass, counter or summary]");
        }
        if (summary && (counter is not null)) {
            return CommandResult.Error(output: $"[{Verb}: summary counts draws, vertices, texels and dispatches, so it takes node and pass but not counter]");
        }

        var selected = m_sources.Where(predicate: source => Selects(
            filter: filter,
            name: source.Name
        )).ToArray();
        var includeGpu = ((gpu is not null) && Selects(
            filter: filter,
            name: GpuSection
        ));
        long? allocated = (Selects(
            filter: filter,
            name: AllocationSection
        )
            ? MeasureRead()
            : null
        );

        if ((selected.Length == 0) && !includeGpu && (allocated is null)) {
            return CommandResult.Error(output: $"[{Verb}: no source is named '{filter}' or sits under it — sources: {string.Join(
                separator: ", ",
                values: Names()
            )}]");
        }

        var nodes = (includeGpu
            ? GpuNodes()
            : []);

        if (includeGpu && (Refuse(
            nodes: nodes,
            query: query
        ) is { } refusal)) {
            return CommandResult.Error(output: refusal);
        }

        return new CommandResult(Output: (json
            ? WriteJson(
                allocated: allocated,
                includeGpu: includeGpu,
                nodes: nodes,
                query: query,
                selected: selected
            )
            : WriteText(
                allocated: allocated,
                gpuText: (includeGpu
                    ? GpuText(
                        nodes: nodes,
                        query: query
                    )
                    : null
                ),
                selected: selected
            )
        ));
    }
    // Asks every GPU node to count its passes' kernel work for a while (IGpuWorkSource.DemandKernelCounting), which a
    // reading of the gpu section also does; a script that takes one reading arms first and waits, so that reading
    // finds the counts instead of the quiet frames before it.
    private CommandResult Arm() {
        var nodes = GpuNodes();

        foreach (var node in nodes) {
            node.Work.DemandKernelCounting();
        }

        return new CommandResult(Output: $"[{Verb}: armed kernel work counting on {nodes.Count} gpu node(s); read after a few frames]");
    }
    // Opens the window `since` reads: every registered source's and render node lifetime's counts recorded and their peaks
    // cleared, and each transfer ledger's recorded work kept by its domain, since node names can alias one ledger.
    private CommandResult Mark(bool json) {
        var nodes = GpuNodes();
        var sources = WindowSources(nodes: nodes);

        m_mark.Open(sources: sources);
        m_markReading = Puck.Hosting.ReadingWindow.Open(state: measurement?.Invoke());
        m_markTransfers.Clear();
        foreach (var node in nodes) {
            if (node.Work.TryReadTransfers(totals: out var totals)) {
                _ = m_markTransfers.TryAdd(key: totals.Domain, value: (node.Name, totals.Recorded));
            }
        }

        return new CommandResult(Output: (json
            ? WriteMarkJson(nodes: nodes, sources: sources)
            : string.Create(provider: CultureInfo.InvariantCulture, handler: $"[{Verb}: marked {sources.Count} source(s) and {m_markTransfers.Count} transfer ledger(s), peaks cleared; {Verb} since lists what moved]")));
    }
    // The values the mark recorded: each source's counts (a peak as it stood before the mark cleared it) and each
    // transfer ledger's recorded work, the reference a reader judges a later window's work against.
    private string WriteMarkJson(List<GpuWorkNode> nodes, List<IWorkCounterSource> sources) {
        var lifetimes = new Dictionary<IWorkCounterSource, string>(comparer: ReferenceEqualityComparer.Instance);
        var buffer = new ArrayBufferWriter<byte>();

        foreach (var node in nodes) {
            if (node.Lifetime is { } lifetime) {
                _ = lifetimes.TryAdd(key: lifetime, value: node.Name);
            }
        }

        using (var writer = new Utf8JsonWriter(bufferWriter: buffer)) {
            writer.WriteStartObject();
            writer.WriteStartArray(propertyName: "marked");
            foreach (var source in sources) {
                var kinds = source.WorkKinds;
                var values = m_mark.Recorded(source: source);

                writer.WriteStartObject();
                writer.WriteString(propertyName: "source", value: source.Name);
                if (lifetimes.TryGetValue(key: source, value: out var node)) {
                    writer.WriteString(propertyName: "node", value: node);
                }
                writer.WriteStartObject(propertyName: "counts");
                for (var index = 0; (index < Math.Min(val1: kinds.Length, val2: values.Length)); index++) {
                    writer.WriteNumber(propertyName: kinds[index].Name, value: values[index]);
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteStartArray(propertyName: "transfers");
            foreach (var (domain, (node, recorded)) in m_markTransfers) {
                writer.WriteStartObject();
                writer.WriteString(propertyName: "node", value: node);
                writer.WriteNumber(propertyName: "domain", value: domain);
                WriteTransferCounts(writer: writer, counts: recorded);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return $"[{Verb}: {Encoding.UTF8.GetString(bytes: buffer.WrittenSpan)}]";
    }
    private static void WriteTransferCounts(Utf8JsonWriter writer, GpuTransferCounts counts) {
        writer.WriteNumber(propertyName: "host-write-operations", value: counts.HostWriteOperations);
        writer.WriteNumber(propertyName: "host-write-bytes", value: counts.HostWriteBytes);
        writer.WriteNumber(propertyName: "copy-operations", value: counts.CopyOperations);
        writer.WriteNumber(propertyName: "buffer-copy-bytes", value: counts.BufferCopyBytes);
    }
    // Lists every count that recorded work since the mark (WorkCounterWindow.Moved) among the sources the filter selects,
    // and, when it selects the gpu section, each transfer ledger's recorded work since the mark and the ledgers gone since.
    private CommandResult Since(string? filter, bool json) {
        if (!m_mark.IsOpen) {
            return CommandResult.Error(output: $"[{Verb}: no mark is open; {Verb} mark opens one]");
        }

        var nodes = GpuNodes();
        var lifetimes = new Dictionary<IWorkCounterSource, string>(comparer: ReferenceEqualityComparer.Instance);

        foreach (var node in nodes) {
            if (node.Lifetime is { } lifetime) {
                _ = lifetimes.TryAdd(key: lifetime, value: node.Name);
            }
        }

        var includeGpu = ((gpu is not null) && Selects(filter: filter, name: GpuSection));
        var selected = m_sources.Where(predicate: source => Selects(filter: filter, name: source.Name)).ToList();

        if ((selected.Count == 0) && !includeGpu) {
            return CommandResult.Error(output: $"[{Verb}: no source is named '{filter}' or sits under it — sources: {string.Join(separator: ", ", values: Names())}]");
        }
        if (includeGpu) {
            selected.AddRange(collection: lifetimes.Keys);
        }

        var moves = new List<WorkCounterMove>();
        var transfers = new List<(string Node, long Domain, bool Begun, GpuTransferCounts Change)>();
        var seen = new HashSet<long>();

        m_mark.Moved(moves: moves, sources: selected);
        if (includeGpu) {
            foreach (var node in nodes) {
                if (!node.Work.TryReadTransfers(totals: out var totals) || !seen.Add(item: totals.Domain)) {
                    continue;
                }

                var begun = m_markTransfers.TryGetValue(key: totals.Domain, value: out var start);
                var change = (begun ? (totals.Recorded - start.Recorded) : totals.Recorded);

                if (change != default) {
                    transfers.Add(item: (node.Name, totals.Domain, begun, change));
                }
            }
        }

        var gone = (includeGpu ? m_markTransfers.Where(predicate: entry => !seen.Contains(item: entry.Key)).Select(selector: static entry => entry.Value.Node).ToArray() : []);

        // Counts since the mark are load-independent, so they are not judged by the quiet stamp.
        var provenance = (m_markReading ?? Puck.Hosting.ReadingWindow.AtStart()).Close(state: measurement?.Invoke(), timing: false);

        return new CommandResult(Output: (json
            ? WriteSinceJson(gone: gone, lifetimes: lifetimes, moves: moves, provenance: provenance, transfers: transfers)
            : WriteSinceText(gone: gone, lifetimes: lifetimes, moves: moves, provenance: provenance, transfers: transfers)));
    }
    private List<IWorkCounterSource> WindowSources(List<GpuWorkNode> nodes) {
        var sources = new List<IWorkCounterSource>(collection: m_sources);

        foreach (var node in nodes) {
            if (node.Lifetime is { } lifetime) {
                sources.Add(item: lifetime);
            }
        }

        return sources;
    }
    private static string WriteSinceJson(List<WorkCounterMove> moves, Dictionary<IWorkCounterSource, string> lifetimes, List<(string Node, long Domain, bool Begun, GpuTransferCounts Change)> transfers, string[] gone, Puck.Hosting.ReadingProvenance provenance) {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(bufferWriter: buffer)) {
            writer.WriteStartObject();
            writer.WriteStartArray(propertyName: "moved");
            foreach (var move in moves) {
                writer.WriteStartObject();
                writer.WriteString(propertyName: "source", value: move.Source.Name);
                if (lifetimes.TryGetValue(key: move.Source, value: out var node)) {
                    writer.WriteString(propertyName: "node", value: node);
                }
                writer.WriteString(propertyName: "kind", value: move.Kind.Name);
                writer.WriteString(propertyName: "unit", value: move.Kind.Unit);
                writer.WriteString(propertyName: "class", value: EnumWireName<WorkClass>.Of(value: move.Kind.Class));
                if (move.Kind.IsPeak) {
                    writer.WriteBoolean(propertyName: "peak", value: true);
                }
                if (move.Begin is { } begin) {
                    writer.WriteNumber(propertyName: "begin", value: begin);
                } else {
                    writer.WriteNull(propertyName: "begin");
                }
                writer.WriteNumber(propertyName: "end", value: move.End);
                writer.WriteNumber(propertyName: "change", value: move.Change);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteStartArray(propertyName: "transfers");
            foreach (var (node, domain, begun, change) in transfers) {
                writer.WriteStartObject();
                writer.WriteString(propertyName: "node", value: node);
                writer.WriteNumber(propertyName: "domain", value: domain);
                writer.WriteBoolean(propertyName: "begun", value: begun);
                WriteTransferCounts(writer: writer, counts: change);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteStartArray(propertyName: "gone");
            foreach (var node in gone) {
                writer.WriteStringValue(value: node);
            }
            writer.WriteEndArray();
            writer.WritePropertyName(propertyName: "provenance");
            provenance.ToJson().WriteTo(writer: writer);
            writer.WriteEndObject();
        }

        return $"[{Verb}: {Encoding.UTF8.GetString(bytes: buffer.WrittenSpan)}]";
    }
    private static string WriteSinceText(List<WorkCounterMove> moves, Dictionary<IWorkCounterSource, string> lifetimes, List<(string Node, long Domain, bool Begun, GpuTransferCounts Change)> transfers, string[] gone, Puck.Hosting.ReadingProvenance provenance) {
        var text = new StringBuilder(value: $"[{Verb}: since mark: {moves.Count} count(s) and {transfers.Count} transfer ledger(s) moved");

        if ((moves.Count == 0) && (transfers.Count == 0)) {
            _ = text.Append(value: "; nothing recorded work");
        }
        _ = text.Append(value: '\n');
        foreach (var move in moves) {
            _ = text.Append(value: move.Source.Name);
            if (lifetimes.TryGetValue(key: move.Source, value: out var node)) {
                _ = text.Append(value: " node ").Append(value: node);
            }
            _ = (move.Kind.IsPeak
                ? text.Append(provider: CultureInfo.InvariantCulture, handler: $" {move.Kind.Name} peak={move.End} {move.Kind.Unit} before={(move.Begin is { } before ? before.ToString(provider: CultureInfo.InvariantCulture) : "-")}\n")
                : text.Append(provider: CultureInfo.InvariantCulture, handler: $" {move.Kind.Name} +{move.Change} {move.Kind.Unit} from={(move.Begin is { } begin ? begin.ToString(provider: CultureInfo.InvariantCulture) : "-")} to={move.End}\n"));
        }
        foreach (var (node, _, begun, change) in transfers) {
            _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $"{GpuSection} transfers node {node}{(begun ? string.Empty : " (new since mark)")} host-writes=+{change.HostWriteOperations} host-write-bytes=+{change.HostWriteBytes} copies=+{change.CopyOperations} copy-bytes=+{change.BufferCopyBytes}\n");
        }
        if (gone.Length > 0) {
            _ = text.Append(value: GpuSection).Append(value: " transfers gone since mark: ").Append(value: string.Join(separator: ", ", value: gone)).Append(value: '\n');
        }
        _ = text.Append(value: "provenance: ").Append(value: provenance.ToString()).Append(value: '\n');

        return text.Append(value: ']').ToString();
    }
    // Clears the peaks of every source the filter selects, opening a reading's window: its peak kinds read the largest
    // value raised after the call (WorkKind.IsPeak), and its totals stand.
    private CommandResult ClearPeaks(string? filter) {
        var selected = m_sources.Where(predicate: source => Selects(
            filter: filter,
            name: source.Name
        )).ToArray();

        if (selected.Length == 0) {
            return CommandResult.Error(output: $"[{Verb}: no source is named '{filter}' or sits under it — sources: {string.Join(
                separator: ", ",
                values: m_sources.Select(selector: static source => source.Name)
            )}]");
        }

        foreach (var source in selected) {
            source.ClearPeaks();
        }

        return new CommandResult(Output: $"[{Verb}: cleared the peaks of {string.Join(
            separator: ", ",
            values: selected.Select(selector: static source => source.Name)
        )}]");
    }
    // Reads the value token after the keyword at index into value; false when the keyword has no value or repeats.
    private static bool TakeValue(WireArgs args, int index, ref string? value) {
        if ((value is not null) || ((index + 1) >= args.Count)) {
            return false;
        }

        value = args[(index + 1)].ToString();

        return true;
    }
    private static bool Selects(string? filter, string name) =>
        ((filter is null) || WorkCounterReport.Matches(
            filter: filter,
            name: name
        ));
    // The refusal text when the query names a node, pass or counter the GPU section does not have; null otherwise.
    private static string? Refuse(List<GpuWorkNode> nodes, GpuQuery query) {
        var selection = query.Selection;

        if ((query.Counter is not null) && !selection.SelectsAnyCount()) {
            return $"[{Verb}: no gpu count starts with '{query.Counter}' — counts are {string.Join(
                separator: ", ",
                values: GpuWork.SubmissionKinds.ToArray().Concat(second: GpuWork.LifetimeKinds.ToArray()).Select(selector: static kind => (kind.Name.StartsWith(
                    comparisonType: StringComparison.Ordinal,
                    value: "gpu."
                )
                    ? kind.Name[4..]
                    : kind.Name)
                )
            )}]";
        }

        if (nodes.Count == 0) {
            return null;
        }

        var named = Selected(
            nodes: nodes,
            query: query
        );

        if (named.Count == 0) {
            var hint = ((nodes.Any(predicate: node => HasPass(
                node: node,
                selection: GpuWorkSelection.ForPass(label: query.Node!)
            )))
                ? $" — '{query.Node}' names a pass; use: {Verb} {GpuSection} pass {query.Node}"
                : string.Empty
            );

            return $"[{Verb}: no gpu node is named '{query.Node}' or sits under it — nodes: {string.Join(
                separator: ", ",
                values: nodes.Take(count: 16).Select(selector: static node => node.Name)
            )}{((nodes.Count > 16) ? $", … ({nodes.Count} in all)" : string.Empty)}{hint}]";
        }

        if ((query.Pass is not null) && !named.Any(predicate: node => HasPass(
            node: node,
            selection: selection
        ))) {
            var sample = new GpuWorkSample();
            var passes = new SortedSet<string>(comparer: StringComparer.Ordinal);

            foreach (var node in named) {
                if (!node.Work.TryReadCompleted(sample: sample)) {
                    continue;
                }
                foreach (var label in sample.PassLabels) {
                    _ = passes.Add(item: label);
                }
            }

            var available = ((passes.Count == 0)
                ? string.Empty
                : $" — passes: {string.Join(separator: ", ", values: passes.Take(count: 16))}{((passes.Count > 16) ? $", … ({passes.Count} in all)" : string.Empty)}");

            return $"[{Verb}: no gpu pass is named '{query.Pass}' or sits under it in {(
                (query.Node is null)
                    ? "any node"
                    : $"node '{query.Node}'"
            )}{available}]";
        }

        return null;
    }
    private static bool HasPass(GpuWorkNode node, GpuWorkSelection selection) {
        var sample = new GpuWorkSample();

        if (!node.Work.TryReadCompleted(sample: sample)) {
            return false;
        }

        foreach (var label in sample.PassLabels) {
            if (selection.IncludesPass(label: label)) {
                return true;
            }
        }

        return false;
    }
    private static List<GpuWorkNode> Selected(List<GpuWorkNode> nodes, GpuQuery query) =>
        ((query.Node is null)
            ? nodes
            : [.. nodes.Where(predicate: node => GpuWorkSelection.Matches(
                filter: query.Node,
                name: node.Name
            ))]
        );
    // Gathers the nodes outside the window, then measures the reads alone.
    private long MeasureRead() {
        m_readNodes.Clear();
        gpu?.CopyNodes(nodes: m_readNodes);

        return AllocationWindow.Measure(window: (m_readWindow ??= ReadEveryCount));
    }
    private void ReadEveryCount() {
        foreach (var source in m_sources) {
            ReadKinds(source: source);
        }

        foreach (var node in m_readNodes) {
            _ = node.Work.TryReadCompleted(sample: m_readSample);
            _ = node.Work.TryReadTransfers(out _);

            if (node.Lifetime is { } lifetime) {
                ReadKinds(source: lifetime);
            }
        }
    }
    private static void ReadKinds(IWorkCounterSource source) {
        foreach (var kind in source.WorkKinds) {
            _ = source.TryRead(
                kind: kind,
                value: out _
            );
        }
    }
    private IEnumerable<string> Names() {
        var names = m_sources.Select(selector: static source => source.Name).Append(element: AllocationSection);

        return ((gpu is null)
            ? names
            : names.Append(element: GpuSection)
        ).Order(comparer: StringComparer.Ordinal);
    }
    private string WriteJson(IWorkCounterSource[] selected, bool includeGpu, List<GpuWorkNode> nodes, GpuQuery query, long? allocated) {
        var buffer = new ArrayBufferWriter<byte>();
        var selection = query.Selection;
        var shown = Selected(
            nodes: nodes,
            query: query
        );

        using (var writer = new Utf8JsonWriter(bufferWriter: buffer)) {
            writer.WriteStartObject();
            writer.WriteStartArray(propertyName: "sources");

            foreach (var source in selected) {
                WorkCounterReport.WriteSource(
                    source: source,
                    writer: writer
                );
            }

            writer.WriteEndArray();

            if (includeGpu) {
                var sample = new GpuWorkSample();

                writer.WriteStartObject(propertyName: GpuSection);
                if (query.Transfers) { writer.WriteString("transfer-scope", GpuWorkReport.TransferScope); }
                writer.WritePropertyName(propertyName: "device");

                if (gpu?.DeviceIdentity is { } identity) {
                    identity.WriteJson(writer: writer);
                } else {
                    writer.WriteNullValue();
                }

                writer.WritePropertyName(propertyName: GpuDeviceCapabilities.Section);

                if (gpu?.DeviceCapabilities is { } capabilities) {
                    capabilities.WriteJson(writer: writer);
                } else {
                    writer.WriteNullValue();
                }

                writer.WriteStartArray(propertyName: "nodes");
                var transfers = (query.Transfers ? GpuWorkReport.ReadTransfers(shown) : null);
                foreach (var node in shown) {
                    if (transfers is not null) { GpuWorkReport.WriteTransfers(writer, node.Name, transfers[node.Work]); continue; }
                    _ = (query.Summary
                        ? GpuWorkReport.TryWriteSummary(
                            node: node,
                            sample: sample,
                            selection: selection,
                            writer: writer
                        )
                        : GpuWorkReport.TryWriteNode(
                            node: node,
                            sample: sample,
                            selection: selection,
                            writer: writer
                        )
                    );
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            if (allocated is { } bytes) {
                writer.WriteStartObject(propertyName: AllocationSection);
                writer.WriteString(
                    propertyName: "gcMode",
                    value: AllocationWindow.GcMode
                );
                writer.WriteStartObject(propertyName: "windows");
                writer.WriteNumber(
                    propertyName: ReadWindow,
                    value: bytes
                );
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            WriteLegend(
                includeGpu: includeGpu,
                nodes: shown,
                query: query,
                selected: selected,
                writer: writer
            );
            writer.WriteEndObject();
        }

        return $"[{Verb}: {Encoding.UTF8.GetString(bytes: buffer.WrittenSpan)}]";
    }
    // Every kind the object reports, once, with its unit and class: the sources' kinds in report order, then the GPU
    // submission and lifetime kinds the query selects when the gpu section is present, and any other kind a node's
    // lifetime counters report (a routed residency's endpoint row, say). A summary reports no kind of its own.
    private static void WriteLegend(Utf8JsonWriter writer, IWorkCounterSource[] selected, bool includeGpu, List<GpuWorkNode> nodes, GpuQuery query) {
        var selection = query.Selection;
        var written = new HashSet<string>(comparer: StringComparer.Ordinal);

        writer.WriteStartObject(propertyName: "kinds");

        // The submission kinds are filtered by column, the lifetime kinds by name, and a source's kinds are not filtered.
        void Write(ReadOnlySpan<WorkKind> kinds, bool submission = false, bool lifetime = false) {
            for (var index = 0; (index < kinds.Length); index++) {
                var kind = kinds[index];

                if ((submission && !selection.IncludesColumn(column: index)) || (lifetime && !selection.IncludesLifetime(kind: kind.Name)) || !written.Add(item: kind.Name)) { continue; }
                WorkCounterReport.WriteKind(
                    kind: kind,
                    writer: writer
                );
            }
        }

        foreach (var source in selected) {
            Write(kinds: source.WorkKinds);
        }

        if (includeGpu && !query.Summary && !query.Transfers) {
            Write(
                kinds: GpuWork.SubmissionKinds,
                submission: true
            );

            if (query.Pass is null) {
                Write(
                    kinds: GpuWork.LifetimeKinds,
                    lifetime: true
                );

                foreach (var node in nodes) {
                    if (node.Lifetime is { } nodeLifetime) {
                        Write(
                            kinds: nodeLifetime.WorkKinds,
                            lifetime: true
                        );
                    }
                }
            }
        }

        writer.WriteEndObject();
    }
    private static string WriteText(IWorkCounterSource[] selected, string? gpuText, long? allocated) {
        var sections = new List<(string Name, Action<StringBuilder> Append)>(capacity: (selected.Length + 2));

        foreach (var source in selected) {
            sections.Add(item: (source.Name, builder => WorkCounterReport.AppendSection(
                builder: builder,
                source: source
            )));
        }

        if (gpuText is not null) {
            sections.Add(item: (GpuSection, builder => builder.Append(value: gpuText)));
        }

        if (allocated is { } bytes) {
            sections.Add(item: (AllocationSection, builder => builder.Append(value: AllocationSection).Append(value: " gc=\"").Append(value: AllocationWindow.GcMode).Append(value: "\"\n").Append(value: ReadWindow).Append(value: ' ').Append(
                provider: CultureInfo.InvariantCulture,
                handler: $"{bytes}"
            ).Append(value: '\n')));
        }

        sections.Sort(comparison: static (left, right) => StringComparer.Ordinal.Compare(
            x: left.Name,
            y: right.Name
        ));

        var text = new StringBuilder(value: $"[{Verb}: ");

        foreach (var (_, append) in sections) {
            append(obj: text);
        }

        return text.Append(value: ']').ToString();
    }
    // The gpu section's text: the device header, then each selected node's lines, or one summary line per node when the
    // query asks for a summary or the lines would pass the budget.
    private string GpuText(List<GpuWorkNode> nodes, GpuQuery query) {
        var builder = new StringBuilder(value: GpuSection);

        _ = ((gpu?.DeviceIdentity is { } identity)
            ? identity.AppendFields(builder: builder)
            : builder.Append(value: " device unavailable")
        ).Append(value: '\n');

        if (gpu?.DeviceCapabilities is { } capabilities) {
            _ = capabilities.AppendFields(builder: builder.Append(value: GpuDeviceCapabilities.Section)).Append(value: '\n');
        }

        if (nodes.Count == 0) {
            return builder.Append(value: "nodes none: the renderer is not built yet\n").ToString();
        }

        var selection = query.Selection;
        var sample = new GpuWorkSample();
        var shown = Selected(
            nodes: nodes,
            query: query
        );
        var header = builder.Length;
        if (query.Transfers) {
            builder.Append("transfer-scope=").Append(GpuWorkReport.TransferScope).Append('\n');
            var transfers = GpuWorkReport.ReadTransfers(shown);
            foreach (var node in shown) { GpuWorkReport.AppendTransfers(builder, node.Name, transfers[node.Work]); }
            return builder.ToString();
        }

        var fold = query.Fold;

        if (!query.Summary) {
            foreach (var node in shown) {
                _ = GpuWorkReport.TryAppendNode(
                    builder: builder,
                    fold: fold,
                    node: node,
                    sample: sample,
                    selection: selection
                );
            }

            if ((builder.Length - header) <= GpuTextBudget) {
                return AppendFold(builder: builder, fold: fold).ToString();
            }

            var characters = (builder.Length - header);

            builder.Length = header;
            fold = query.Fold;
            _ = builder.Append(provider: CultureInfo.InvariantCulture, handler: $"summary: the lines for these nodes run {characters} characters, past the {GpuTextBudget} the readout prints; showing one line per node — narrow with node <name>, pass <label> or counter <prefix>\n");
        }

        foreach (var node in shown) {
            _ = GpuWorkReport.TryAppendSummary(
                builder: builder,
                fold: fold,
                node: node,
                sample: sample,
                selection: selection
            );
        }

        return AppendFold(builder: builder, fold: fold).ToString();
    }
    // The line that counts what a readout folded, or nothing when it folded none.
    private static StringBuilder AppendFold(StringBuilder builder, IdleFold? fold) =>
        ((fold?.Describe() is { } line) ? builder.Append(value: line).Append(value: '\n') : builder);
    private List<GpuWorkNode> GpuNodes() {
        var nodes = new List<GpuWorkNode>();

        gpu?.CopyNodes(nodes: nodes);

        return nodes;
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Host,
            bindability: CommandBindability.Unbindable,
            description: $"Echoes every registered work counter: {WorldCountersForms.Spelling}. One section per counter source, sorted by name — the source's dotted name, then a `<kind> <value>` line per kind it counts (a total only goes up, so a reader diffs two reads; a peak kind, `\"peak\":true` in the --json legend, holds the largest value one step of its owner's work raised since `world.counters <source-or-prefix> clear-peaks` cleared that source's peaks, so a reading clears them at the start of its window and reads them at its end). The `{GpuSection}` section's header names the device (backend, adapter, vendor and device ids, driver version, API version), then a `capabilities` line names what it can bind (descriptor sets or root-signature words, push-constant bytes, per-stage descriptor limits, and on Direct3D 12 the binding tier, root signature version, shader model and heap sizes), then it holds each render node's GPU work for its newest completed submission: per node (world first, then its hosted pipelines, overlay, view:<name>) a `node <name> work submission=S revision=R` line, one `work <pass> executed|skipped|not-reached` line per pass with its counts, `work outside` for work between passes, and `work lifetime` for created objects; `work unavailable` until a submission completes. A full `{GpuSection}` answer runs to hundreds of kilobytes in a large world, so narrow it: `node <name>` keeps one node (and the nodes under it, `session$26` keeps `session$26$24`), `pass <label>` keeps one pass (`sdf.world$mesh`, or `sdf.world` for every pass under it) in every node that has it and drops the lifetime, owned-bytes and outside lines, `counter <prefix>` keeps the counts whose name starts with the prefix (`draws` keeps draws and draws.indirect; `vertices`, `texels`), and `summary` prints one `node <name> draws=N vertices=N texels=N dispatches=N` line per node (dispatches are direct and indirect together; with `pass`, only that pass). `transfers` reports cumulative host-write/copy work at submission/discard checkpoints, accepted submissions and known completion by ordered ledger domain. Open records are excluded; image-copy bytes and physical bus traffic are not inferred. Coverage is limited to reported render-device ledger domains, excluding external-source threads/devices. It takes node but not pass/counter/summary. The other options combine; node, pass and counter select the `{GpuSection}` section by themselves. Bare summary keeps every available source and summarizes GPU nodes when present, including on a headless host. A text `{GpuSection}` section folds what did nothing into one closing line, `idle: <reason> <n> <family>s, …; <reason> … (… use 'all' to list)`: a node with no completed submission (`unavailable`), a node none of whose selected passes counted anything (`idle`), a pass that did not execute (`skipped`, `not-reached`) or counted only zeros, and a detail row of zeros (`zero`), each counted under the leading letters of its node's name (`source`, `session`, `view`), so the world, its sessions and the machine screens that rendered stay readable. `all` lists every node, pass and row as before, and naming a node (`node <name>`) lists that node and the nodes under it whole; --json never folds. A text `{GpuSection}` section that would pass {GpuTextBudget} characters prints the summary form under a note saying so. The `{AllocationSection}` section names the GC mode and the fewest managed bytes one read of every count allocated ({ReadWindow}, the least of up to {AllocationWindow.MaximumWindows} reads; only zero or not zero means anything). A filter selects the sections named by it or under it by whole dotted segments (world.counters {GpuSection}, world.counters state). --json prints one line of JSON: {{\"sources\":[{{\"name\":…,\"counts\":{{\"<kind>\":<value>}}}}],\"{GpuSection}\":{{\"device\":{{…}},\"capabilities\":{{…}},\"nodes\":[…]}},\"{AllocationSection}\":{{\"gcMode\":…,\"windows\":{{\"{ReadWindow}\":<bytes>}}}},\"kinds\":{{\"<kind>\":{{\"unit\":…,\"class\":\"deterministic|per-backend-deterministic|pacing\",\"peak\":true for a peak}}}}}}; the options narrow its nodes the same way and `summary` writes each node as {{\"name\":…,\"summary\":{{\"draws\":…,\"vertices\":…,\"texels\":…,\"dispatches\":…}}}}, and the JSON is never replaced by a summary. Each pass counts its own kernel work (steps, texels, shapes, rejected hits, the occlusion draws) only while a reading demands it, so a frame outside a reading pays nothing for it: a reading of the {GpuSection} section demands counting for the next frames, and a sample recorded before reads `kernel-counts=off` (`\"kernelCounts\":false` in --json) with those counts zero, so read again after a few frames; `world.counters arm` demands it without reading, for a script that takes one reading. Host-recorded counts (dispatches, uploads, draw calls) and the named detail rows run always. `mark` opens a window over every count the World keeps: it records each source's and each render node lifetime's values and each GPU transfer ledger's recorded work (by its domain, since node names can alias one ledger), then clears every peak; `mark --json` answers what it recorded, {{\"marked\":[{{\"source\":…,\"node\":<render node, for a lifetime count>,\"counts\":{{\"<kind>\":<value, a peak as it stood before the mark cleared it>}}}}],\"transfers\":[{{\"node\":…,\"domain\":…,\"host-write-operations\":…,\"host-write-bytes\":…,\"copy-operations\":…,\"buffer-copy-bytes\":…}}]}}, the reference a later window's work is judged against. `[<source-or-prefix>] since [--json]` lists only what recorded work since the mark: each total whose value changed (`+<change> <unit> from=<at mark> to=<now>`), each peak raised above zero (`peak=<now> before=<the peak the mark cleared>`), a source the mark did not see counted from nothing, and, when the filter selects the `{GpuSection}` section, each transfer ledger's host writes and copies since the mark and the ledgers gone since; `nothing recorded work` when none moved. --json writes {{\"moved\":[{{\"source\":…,\"node\":<render node, for a lifetime count>,\"kind\":…,\"unit\":…,\"class\":…,\"peak\":true for a peak,\"begin\":<at mark or null>,\"end\":…,\"change\":…}}],\"transfers\":[{{\"node\":…,\"domain\":…,\"begun\":<false for a ledger new since the mark>,\"host-write-operations\":…,\"host-write-bytes\":…,\"copy-operations\":…,\"buffer-copy-bytes\":…}}],\"gone\":[<node>]}}. A settled World held still should list nothing; `puck bench idle` reads a still window and two edits this way.",
            forms: WorldCountersForms,
            handler: (_, args) => Describe(args: args),
            name: Verb
        );
    }
}
