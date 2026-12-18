using System.Globalization;
using System.Collections.Concurrent;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Puck.Abstractions;

namespace Puck.Assets;

/// <summary>
/// The identity of the code reachable from a set of roots in a deployed build (<see cref="CodeClosure"/>), remembered
/// across processes and builds: the walk reads every reached assembly's IL and costs seconds on a large closure, so each
/// set of roots is walked once per distinct code and every later process reads the hash back, whichever build directory
/// it runs from (a checkout's bin, a World artifact published per source state). What it remembers is the hash and the
/// module version identity of every assembly the walk read, for the few builds most recently walked; a record stands
/// while each of those assemblies still carries the identity it was walked under, so an edit to code the closure never
/// read keeps the record (deterministic builds give an unchanged assembly the same identity), and an edit to an assembly
/// it read walks again. The walk itself runs only when the hash is not remembered or a caller asks what the
/// closure reads (<see cref="Reads"/>, which a hot-reloaded process asks to fold <see cref="CodeRevision.AppliedTo"/>).
/// The entries are derived products in a content-addressed store (<see cref="MemoDirectory"/>, else code under the
/// per-user derived directory); an absent, damaged or stale entry is an ordinary miss.
/// </summary>
public sealed class CodeIdentity {
    /// <summary>Gets or sets the host-selected store for code walks. Set before starting any walks. A player
    /// reads packaged derived products but remembers its walks outside the package.</summary>
    public static string? MemoDirectory { get; set; }

    // The kind an entry is set under in the store.
    private const string Kind = "code-identity";

    private readonly string m_directory;
    private readonly IReadOnlyList<(string Assembly, string Type, string? Method)> m_roots;
    private readonly IReadOnlySet<string> m_stopTypes;
    private readonly IReadOnlyDictionary<string, string>? m_neutralHidden;
    private readonly bool m_reportUnlisted;
    private readonly Lazy<CodeClosure> m_closure;
    private readonly Lazy<UInt128> m_hash;

    private CodeIdentity(string directory, IReadOnlyList<(string Assembly, string Type, string? Method)> roots, IReadOnlySet<string> stopTypes,
        IReadOnlyDictionary<string, string>? neutralHidden, bool reportUnlisted) {
        m_directory = Path.GetFullPath(path: directory);
        m_roots = roots;
        m_stopTypes = stopTypes;
        m_neutralHidden = neutralHidden;
        m_reportUnlisted = reportUnlisted;
        m_closure = new Lazy<CodeClosure>(valueFactory: Walk);
        m_hash = new Lazy<UInt128>(valueFactory: Remembered);
    }

    /// <summary>Returns the remembered identity of the code reachable from roots in a deployed build. Nothing is walked
    /// or read until the identity is asked for.</summary>
    /// <param name="directory">The build directory.</param>
    /// <param name="roots">Assembly, full type name and method name (all overloads), or null for the whole type.</param>
    /// <param name="stopTypes">Full names of the types whose called bodies are transport or cache boundaries
    /// (<see cref="CodeClosure.Of"/>).</param>
    /// <param name="neutralHidden">The neutrality reasons keyed as in <see cref="CodeClosure.Of"/>.</param>
    /// <param name="reportUnlisted">Whether to report folded hidden members through engine diagnostics. Inspection tools
    /// can print the same findings from <see cref="Closure"/>.</param>
    /// <returns>The identity.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="directory"/> or <paramref name="roots"/> is
    /// <see langword="null"/>.</exception>
    public static CodeIdentity Of(string directory, IReadOnlyList<(string Assembly, string Type, string? Method)> roots, IReadOnlySet<string>? stopTypes = null,
        IReadOnlyDictionary<string, string>? neutralHidden = null, bool reportUnlisted = true) {
        ArgumentNullException.ThrowIfNull(argument: directory);
        ArgumentNullException.ThrowIfNull(argument: roots);

        return new CodeIdentity(directory: directory, roots: roots, stopTypes: (stopTypes ?? new HashSet<string>(comparer: StringComparer.Ordinal)), neutralHidden: neutralHidden, reportUnlisted: reportUnlisted);
    }

    /// <summary>Gets the identity of the reachable code and layouts (<see cref="CodeClosure.Hash"/>), remembered for the
    /// build when an earlier process walked it.</summary>
    public UInt128 Hash => m_hash.Value;
    /// <summary>Gets the walked closure, walking it on first use.</summary>
    public CodeClosure Closure => m_closure.Value;

    /// <summary>Returns whether an applied metadata update to a type invalidates this identity (<see cref="CodeClosure.Reads"/>);
    /// walks the closure on first use.</summary>
    /// <param name="type">The updated type.</param>
    /// <returns>Whether the closure reads it.</returns>
    public bool Reads(Type type) => Closure.Reads(type: type);
    /// <summary>Returns the identity with every applied update to code it reads folded in
    /// (<see cref="CodeRevision.AppliedTo"/>): the hash as 32 lower-case hex digits while none applies, otherwise the hash
    /// and the update's token.</summary>
    /// <returns>The identity text.</returns>
    public string Applied() {
        var hash = Hash.ToString(format: "x32", provider: CultureInfo.InvariantCulture);
        var applied = CodeRevision.AppliedTo(reads: Reads);

        return ((applied.Length == 0) ? hash : $"{hash}.{applied}");
    }

    private CodeClosure Walk() => CodeClosure.Of(directory: m_directory, neutralHidden: m_neutralHidden, roots: m_roots, stopTypes: m_stopTypes);

    // The module version of the assembly that walks and records closures (CodeClosure, and this type), which every record
    // is a product of.
    private static readonly Guid WalkerVersion = typeof(CodeClosure).Assembly.ManifestModule.ModuleVersionId;

    // The records an entry keeps, newest first: enough for the builds one machine runs side by side (a checkout's bin, a
    // World artifact per source state, a worktree's), so none walks again because another took the entry's place.
    private const int KeptRecords = 8;

    private UInt128? Read(ContentAddressedStore store, ContentPin input, out string[] records) {
        records = [];
        if (store.TryResolveDerived(kind: Kind, inputHash: input, hash: out var pin) && store.TryGet(pin: pin, content: out var entry)) {
            records = Encoding.UTF8.GetString(bytes: entry).Split(options: StringSplitOptions.RemoveEmptyEntries, separator: RecordSeparator);
            foreach (var record in records) {
                if (TryStand(record: record, hash: out var held)) { return held; }
            }
        }
        return null;
    }
    // The hash a remembered record holds while every assembly it names still carries the version it was walked under,
    // else the walk's, which is remembered for the next process beside the records it did not replace.
    private UInt128 Remembered() {
        var input = InputPin();
        var directory = (MemoDirectory ?? Path.Join(path1: PuckUserDirectory.Resolve(name: "derived"), path2: "code"));

        // A release's headless boot already walked the code needed to open the window. Reuse those records
        // even on the first start, under the very same module checks as a locally remembered walk.
        if (DerivedBytes.DefaultDirectory is { } derived) {
            var package = Path.Join(path1: derived, path2: "code");

            if (!PuckPaths.Comparer.Equals(x: package, y: directory)) {
                try {
                    if (Read(input: input, records: out _, store: ContentAddressedStore.OpenPackage(root: package)) is { } shipped) { return shipped; }
                } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or BadImageFormatException)) {
                    // A missing or unreadable package leaves the writable cache in play.
                }
            }
        }
        ContentAddressedStore? store = null;
        string[] records = [];

        try {
            store = new ContentAddressedStore(root: directory, retention: new CacheBound(MaxBytes: (4L << 20), MaxEntries: 4096));
            if (Read(input: input, records: out records, store: store) is { } held) { return held; }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            store = null;
        } catch (BadImageFormatException) {
            // An assembly the record names is not a readable image (half written by a build): the record cannot stand, and
            // the walk below reads the build as it is.
        }

        var closure = Closure;
        var unlisted = closure.Hidden.Where(predicate: static entry => (entry.Value.Reason is null))
            .Select(selector: static entry => $"{entry.Key}\t{entry.Value.Chain}").ToArray();

        ReportUnlisted(lines: unlisted);

        if (store is not null) {
            try {
                var walked = Record(closure: closure, unlisted: unlisted);
                var kept = string.Join(separator: RecordSeparator, values: records.Where(predicate: record => !string.Equals(a: record, b: walked, comparisonType: StringComparison.Ordinal)).Prepend(element: walked).Take(count: KeptRecords));

                store.SetDerived(inputHash: input, kind: Kind, outputHash: store.Put(content: Encoding.UTF8.GetBytes(s: kept)));
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                // A refused write only costs the next process a walk.
            }
        }
        return closure.Hash;
    }
    // What the walk is asked: the roots, stop types and neutrality policy, each delimited by length. The build directory
    // is not asked: a closure's hash is a function of the code it reads, which its record pins by module version, so
    // every build on the machine (a checkout's bin, each World artifact, a worktree's) that carries the same assemblies
    // reads the one walk's record, and a build that differs keeps its own record beside the others (KeptRecords). The
    // walker's own module version is asked too: a record says what an earlier walker reached, and a walker that reaches
    // differently (a new kind of edge followed, a member hashed otherwise) must never serve it.
    private ContentPin InputPin() {
        var text = new StringBuilder();

        _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $"w{WalkerVersion:N}");
        foreach (var (assembly, type, method) in m_roots) {
            _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $"r{assembly.Length}:{assembly}{type.Length}:{type}{(method?.Length ?? -1)}:{method}");
        }
        foreach (var stop in m_stopTypes.Order(comparer: StringComparer.Ordinal)) {
            _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $"s{stop.Length}:{stop}");
        }
        if (m_neutralHidden is not null) {
            foreach (var (member, reason) in m_neutralHidden.OrderBy(keySelector: static pair => pair.Key, comparer: StringComparer.Ordinal)) {
                _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $"n{member.Length}:{member}{reason.Length}:{reason}");
            }
        }
        return ContentPin.OfText(text: text);
    }

    // Records are separated by a blank line; a record's own lines are never empty.
    private const string RecordSeparator = "\n\n";

    // A record: the hash, each assembly and its version, then tab-separated unlisted members and their chains.
    private static string Record(CodeClosure closure, string[] unlisted) {
        var text = new StringBuilder();

        _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $"{closure.Hash:x32}");
        foreach (var (assembly, version) in closure.Assemblies) {
            _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $"\n{assembly} {version:N}");
        }
        foreach (var line in unlisted) { _ = text.Append(value: '\n').Append(value: line); }
        return text.ToString();
    }
    // Whether a record stands in this build: every assembly it names carries the module version it names, or is still
    // absent when it names none.
    private bool TryStand(string record, out UInt128 hash) {
        hash = default;

        var lines = record.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n');

        if ((lines.Length == 0) || !UInt128.TryParse(s: lines[0], style: NumberStyles.HexNumber, provider: CultureInfo.InvariantCulture, result: out var held)) { return false; }
        var index = 1;

        for (; ((index < lines.Length) && !lines[index].Contains(value: '\t')); index++) {
            var parts = lines[index].Split(separator: ' ');

            if ((parts.Length != 2) || !Guid.TryParseExact(input: parts[1], format: "N", result: out var version) || (VersionOf(assembly: parts[0]) != version)) { return false; }
        }
        ReportUnlisted(lines: lines.AsSpan(start: index));
        hash = held;
        return true;
    }

    // A member can be hidden in several identities. Report the first chain once per process, even on a warm start.
    private static readonly ConcurrentDictionary<string, byte> Reported = new(comparer: StringComparer.Ordinal);

    private void ReportUnlisted(ReadOnlySpan<string> lines) {
        if (lines.IsEmpty || !m_reportUnlisted || (EngineDiagnostics.For(source: "Puck.Assets") is not { } diagnostics)) { return; }
        foreach (var line in lines) {
            var tab = line.IndexOf(value: '\t');

            if (tab <= 0) { continue; }
            var member = line[..tab];

            if (Reported.TryAdd(key: member, value: 0)) {
                diagnostics.WriteLine(value: $"[code identity] Unlisted hidden member folded into the identity. {CodeClosure.UnlistedGuidance}\n  {member} <- {line[(tab + 1)..]}");
            }
        }
    }
    // An assembly's module version identity in the build, or the empty identity when the build holds no such assembly.
    // Read from the image each time: it is a header read, and no file fact (a length, a write time) stands in for it.
    private Guid VersionOf(string assembly) {
        var path = Path.Combine(path1: m_directory, path2: (assembly + ".dll"));

        if (!File.Exists(path: path)) { return Guid.Empty; }
        using var stream = File.OpenRead(path: path);
        using var pe = new PEReader(peStream: stream);
        var metadata = pe.GetMetadataReader();

        return metadata.GetGuid(handle: metadata.GetModuleDefinition().Mvid);
    }
}
