using Puck.Abstractions;
using Puck.Confinement;
using Puck.Shaders;
using Puck.SignedDistance;
using System.Globalization;

namespace Puck.SdfVm;

// A hint beside the shader cache, never the truth: the boot units (SdfShadePipelines.BuildBootAsync) the cache holds, each
// by its programs' identities, the kernels it specializes and each kernel's cache key. A boot whose programs differ from a
// cached unit's by a few reuses that unit's bytecode for the programs it still holds, though the unit's sources (the
// programs no longer wanted) are gone, and compiles only the rest, one program a unit. A hint is bound to everything that
// enters a unit's bytecode besides its programs (its scope: the running kernels, the op semantics, the generator and the
// target); a stale, damaged or missing hint, or one whose bytecode the cache no longer holds, is a miss.
internal static class SdfShadeSetHints {
    internal const string FileName = "shade-sets.txt";
    private const int Capacity = 32;
    private static readonly Lock Gate = new();

    internal sealed record Hint(string Scope, uint Ready, string[] Identities, (SdfKernel Kernel, string Key)[] Keys);

    internal static string ScopeOf(string interpreter, ShaderTarget target, SdfShadeVariant variant) => ContentDigest.HexOfText(
        text: $"{interpreter}\n{(int)variant}\n{SdfShadeOps.Fingerprint}\n{typeof(SdfShadeHlsl).Assembly.ManifestModule.ModuleVersionId}\n{target}");

    // The hints of a scope, most recently written first.
    internal static Hint[] Read(string directory, string scope) {
        lock (Gate) {
            return [.. ReadAll(directory: directory).Where(hint => string.Equals(a: hint.Scope, b: scope, comparisonType: StringComparison.Ordinal))];
        }
    }
    // Records a unit's hint first, dropping an older one for the same programs and any past the capacity. A failed write
    // loses the hint, which is a miss on a later boot.
    internal static void Write(string directory, Hint hint) {
        lock (Gate) {
            var held = ReadAll(directory: directory)
                .Where(other => !(string.Equals(a: other.Scope, b: hint.Scope, comparisonType: StringComparison.Ordinal) && other.Identities.SequenceEqual(second: hint.Identities, comparer: StringComparer.Ordinal)))
                .Take(count: (Capacity - 1));
            var text = string.Join(separator: '\n', values: held.Prepend(element: hint).Select(selector: Format));

            try {
                AtomicFile.WriteAllText(path: Path.Join(path1: directory, path2: FileName), contents: text);
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[world.shaders: boot hint not written: {exception.Message}]");
            }
        }
    }

    private static List<Hint> ReadAll(string directory) {
        string text;

        try {
            text = File.ReadAllText(path: Path.Join(path1: directory, path2: FileName));
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return [];
        }

        var hints = new List<Hint>();

        foreach (var line in text.Split(separator: '\n', options: StringSplitOptions.RemoveEmptyEntries)) {
            if (Parse(line: line) is { } hint) { hints.Add(item: hint); }
        }
        return hints;
    }
    private static string Format(Hint hint) => string.Join(separator: '\t',
        hint.Scope,
        hint.Ready.ToString(provider: CultureInfo.InvariantCulture),
        string.Join(separator: ',', values: hint.Identities),
        string.Join(separator: ',', values: hint.Keys.Select(selector: static key => $"{SdfKernelSet.StemOf(kernel: key.Kernel)}={key.Key}")));
    private static Hint? Parse(string line) {
        var fields = line.Split(separator: '\t');

        if ((fields.Length != 4) || !uint.TryParse(s: fields[1], provider: CultureInfo.InvariantCulture, result: out var ready)) { return null; }

        var keys = new List<(SdfKernel Kernel, string Key)>();

        foreach (var pair in fields[3].Split(separator: ',', options: StringSplitOptions.RemoveEmptyEntries)) {
            var at = pair.IndexOf(value: '=', comparisonType: StringComparison.Ordinal);
            // A kernel is named by its stem, which no reordering of SdfKernel moves.
            var stem = ((at > 0) ? pair[..at] : string.Empty);
            var kernel = SdfShadeKernels.Specialized.FirstOrDefault(predicate: candidate => string.Equals(a: SdfKernelSet.StemOf(kernel: candidate), b: stem, comparisonType: StringComparison.Ordinal), defaultValue: (SdfKernel)(-1));

            if (kernel == (SdfKernel)(-1)) {
                return null;
            }
            keys.Add(item: (kernel, pair[(at + 1)..]));
        }

        var identities = fields[2].Split(separator: ',', options: StringSplitOptions.RemoveEmptyEntries);

        return ((identities.Length == 0) || (keys.Count == 0)) ? null : new Hint(Scope: fields[0], Ready: ready, Identities: identities, Keys: [.. keys]);
    }
}
