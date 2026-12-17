using System.Globalization;
using Puck.Hosting;

namespace Puck.Cli;

/// <summary>The published build named by a lease record and the newest launcher protocol it can resolve.
/// The first four lines predate protocol negotiation, so a record without line five names a protocol-one reader.</summary>
public sealed record CliLeaseSpeaker(string Directory, int LauncherProtocol, int ResolverCapability, string Entry) {
    public static CliLeaseSpeaker? Read(string[]? lines) {
        if (lines is not [_, _, _, var directory, ..] || !Path.IsPathFullyQualified(path: directory)) { return null; }
        var protocol = 1;

        if ((lines.Length > 4) && !int.TryParse(s: lines[4], provider: CultureInfo.InvariantCulture, result: out protocol)) { return null; }
        var resolver = 0;

        if ((lines.Length > 5) && !int.TryParse(s: lines[5], provider: CultureInfo.InvariantCulture, result: out resolver)) { return null; }
        var entry = (lines is [_, _, _, _, _, _, "Puck.Cli.Tools.dll", ..]) ? "Puck.Cli.Tools.dll" : "Puck.Cli.dll";

        return new CliLeaseSpeaker(Directory: Path.TrimEndingDirectorySeparator(path: directory), LauncherProtocol: protocol, ResolverCapability: resolver, Entry: entry);
    }

    /// <summary>Only a live publication in the expected store can serve a checkout.</summary>
    public string? PublishedKey(string store) {
        if (!Puck.Confinement.FileSystemCase.Comparer.Equals(x: store, y: Path.GetDirectoryName(path: Directory))) { return null; }
        var name = Path.GetFileName(path: Directory);
        var dot = name.IndexOf(value: '.');

        if (dot <= 0) { return null; }
        var key = name[..dot];

        return File.Exists(path: Path.Combine(path1: store, path2: $"{key}.lease")) &&
            (LiveFiles.ReadLines(path: Path.Combine(path1: store, path2: $"{key}.entry")) is [var entry]) &&
            string.Equals(a: entry, b: name, comparisonType: StringComparison.Ordinal) &&
            System.IO.Directory.Exists(path: Directory) ? key : null;
    }

    internal string Lines => $"{Directory}\n{LauncherProtocol.ToString(provider: CultureInfo.InvariantCulture)}\n{ResolverCapability.ToString(provider: CultureInfo.InvariantCulture)}\n{Entry}\n";
}
