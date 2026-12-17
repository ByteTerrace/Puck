using NuGet.Versioning;

namespace Puck.Cli;

/// <summary>Reads the version of a package, an npm module or a Git tag into the one version type the repository compares
/// with (<see cref="NuGetVersion"/>): up to four numbers, an optional <c>-prerelease</c> suffix, a <c>v</c> in front of a
/// tag and <c>+build</c> metadata, the last two dropped. Anything else (a URL, a range) is no version.</summary>
public static class DependencyVersions {
    /// <summary>Creates an empty set of version spellings, ordered by version, for the versions of one package.</summary>
    /// <returns>The set; it must only hold spellings <see cref="Parse"/> reads.</returns>
    public static SortedSet<string> NewSet() => new(comparer: Comparer<string>.Create(comparison: static (left, right) => Parse(text: left).CompareTo(other: Parse(text: right))));
    /// <summary>Reads a version. Its <see cref="NuGetVersion.OriginalVersion"/> is the spelling without the <c>v</c> and the
    /// build metadata.</summary>
    /// <param name="text">The spelling.</param>
    /// <param name="version">The version when <paramref name="text"/> is one.</param>
    /// <returns>Whether <paramref name="text"/> is a version.</returns>
    public static bool TryParse(string? text, out NuGetVersion version) => NuGetVersion.TryParse(value: (text ?? string.Empty).Trim().TrimStart(trimChar: 'v').Split(separator: '+')[0], version: out version!);
    /// <summary>Reads a version that must be well formed.</summary>
    /// <param name="text">The spelling.</param>
    /// <returns>The version.</returns>
    /// <exception cref="FormatException"><paramref name="text"/> is not a version.</exception>
    public static NuGetVersion Parse(string text) =>
        (TryParse(text: text, version: out var version) ? version : throw new FormatException(message: $"'{text}' is not a version."));
    /// <summary>The highest of the stable versions among <paramref name="spellings"/> that satisfy <paramref name="admits"/>.</summary>
    /// <param name="spellings">The candidate spellings; one that is not a version is skipped.</param>
    /// <param name="admits">Which candidates count.</param>
    /// <returns>The highest, or <see langword="null"/> when none counts.</returns>
    public static NuGetVersion? HighestStable(IEnumerable<string> spellings, Func<NuGetVersion, bool>? admits = null) => spellings
        .Select(selector: static spelling => (TryParse(text: spelling, version: out var version) ? version : null))
        .OfType<NuGetVersion>()
        .Where(predicate: version => (!version.IsPrerelease && (admits?.Invoke(arg: version) ?? true)))
        .Max();
}
