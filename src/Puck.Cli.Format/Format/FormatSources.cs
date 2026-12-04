using Puck.Cli.Source;

namespace Puck.Cli.Format;

// Which files `format` owns, decided once for a tree walk, a --file-list, and a pull request's changed paths: C#
// sources other than generated ones, and .puck sources, outside FileWalk's shared prune set and outside the
// quarantined experimental trees.
public static class FormatSources {
    // A directory marker opting its subtree out of formatting (for example, spelling-equivalence fixtures that must
    // keep alternate spellings intact).
    public const string NoFormatMarker = ".noformat";

    // Only format prunes experimental/: search and declarations read quarantine as prior art; format never improves it.
    private static readonly string[] FormatOnlyPruned = ["experimental"];

    public static bool IsCSharp(string path) =>
        (path.EndsWith(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: ".cs"
        )
        && !path.EndsWith(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: ".g.cs"
        )
        && !path.EndsWith(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: ".generated.cs"
        ));
    public static bool IsPuck(string path) =>
        path.EndsWith(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: ".puck"
        );
    public static bool IsFormattable(string path) => (IsCSharp(path: path) || IsPuck(path: path));
    // Whether `path` sits in or beneath a directory carrying `.noformat`, ascending to the checkout boundary (`.git`
    // or `Puck.slnx`) so a marker outside the checkout never disables formatting inside it.
    public static bool IsOptedOut(string path) =>
        IsOptedOut(
            cache: null,
            path: path
        );
    // A forward-slashed path relative to the repository root, as git reports it: formattable, contained, and under no
    // pruned directory.
    public static bool Admits(string path) =>
        (IsFormattable(path: path)
        && Puck.Confinement.PortablePath.IsRelative(path: path)
        && !path.Split('/').Any(predicate: static part => IsPruned(name: part)));
    // Every formattable file under `root` outside opted-out subtrees, or null when `root` does not exist (already reported).
    public static List<string>? Enumerate(string root) {
        var optOutCache = new Dictionary<string, bool>(comparer: StringComparer.OrdinalIgnoreCase);

        return FileWalk.Enumerate(
            admit: path => (IsFormattable(path: path) && !IsOptedOut(
                cache: optOutCache,
                path: path
            )),
            exclude: [.. FormatOnlyPruned.Select(selector: static name => new CliGlob(glob: name))],
            include: [],
            roots: [root],
            verb: "format"
        );
    }

    internal static bool IsOptedOut(string path, Dictionary<string, bool>? cache) {
        var directory = Path.GetDirectoryName(path: Path.GetFullPath(path: path));

        return ((directory is not null) && IsDirectoryOptedOut(
            cache: cache,
            directory: directory
        ));
    }

    private static bool IsDirectoryOptedOut(string directory, Dictionary<string, bool>? cache) {
        if (
            (cache is not null) &&
            cache.TryGetValue(
                key: directory,
                value: out var cached
            )
        ) {
            return cached;
        }

        bool optedOut;

        if (File.Exists(path: Path.Combine(
            path1: directory,
            path2: NoFormatMarker
        ))) {
            optedOut = true;
        } else if (
            Path.Exists(path: Path.Combine(
                path1: directory,
                path2: ".git"
            )) ||
            File.Exists(path: Path.Combine(
                path1: directory,
                path2: "Puck.slnx"
            ))
        ) {
            optedOut = false;
        } else {
            var parent = Path.GetDirectoryName(path: directory);

            optedOut = ((parent is not null) && IsDirectoryOptedOut(
                cache: cache,
                directory: parent
            ));
        }

        if (cache is not null) {
            cache[directory] = optedOut;
        }

        return optedOut;
    }
    private static bool IsPruned(string name) =>
        (FileWalk.SkipDirectories.Contains(item: name) || FormatOnlyPruned.Contains(
            comparer: StringComparer.OrdinalIgnoreCase,
            value: name
        ));
}
