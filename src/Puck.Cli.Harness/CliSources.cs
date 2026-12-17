using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Puck.Cli;

/// <summary>One worktree's CLI inputs. Line one of build/cli.inputs is the minimum resolver protocol.
/// The remaining lines name the roots the CLI's build reads, as <c>puck generate cli-inputs</c> walks them.</summary>
public sealed record CliSources(string Checkout, string CommonDirectory, string Key) {
    public const string StoreName = "puck-cli";
    public const string Entry = "Puck.Cli.dll";
    public BuildArtifactStore Store => new(root: Path.Combine(path1: CommonDirectory, path2: StoreName), capacity: 16);
    public const int Protocol = 1;
    public const string Project = "src/Puck.Cli/Puck.Cli.csproj";
    public const string Inputs = "build/cli.inputs";
    /// <summary>The machine's shared lease directory: <c>LeaseFiles.DirectoryUnderCheckout</c> in the main checkout.</summary>
    public string LeaseRoot => Path.Combine(path1: Path.GetDirectoryName(path: CommonDirectory)!, path2: ".claude", path3: "leases");

    /// <summary>Opens the build the lease root's protocol record names (<c>CliLease.AgreeOnProtocol</c>): the most recent
    /// published CLI to take a lease, which speaks the recorded lease protocol and so can take the build lease a cache miss
    /// needs when an installed helper is older. Only a build this checkout's store publishes is run. Null otherwise.</summary>
    public BuildArtifact? OpenLeaseSpeaker() {
        if (Puck.Hosting.LiveFiles.ReadLines(path: Path.Combine(path1: LeaseRoot, path2: "protocol")) is not [_, _, _, var build, ..] ||
            !Path.IsPathFullyQualified(path: build) || !string.Equals(a: Path.GetDirectoryName(path: build), b: Store.Root, comparisonType: StringComparison.OrdinalIgnoreCase)) {
            return null;
        }
        var name = Path.GetFileName(path: build);
        var key = name[..Math.Max(0, name.IndexOf(value: '.'))];

        return IsKey(text: key) ? Store.OpenPublished(artifactName: Entry, key: key) : null;
    }

    /// <summary>The file in the launcher's directory naming its installed helper's key (<c>CliLauncher</c>).</summary>
    public const string HelperPointer = "puck-helper";

    /// <summary>Opens the helper installed beside a launcher, in its own store under <see cref="StoreName"/>.</summary>
    /// <param name="directory">The launcher's directory.</param>
    /// <returns>The held helper build, or null when the pointer names no published helper.</returns>
    public static BuildArtifact? OpenHelper(string directory) =>
        ((Puck.Hosting.LiveFiles.ReadLines(path: Path.Combine(path1: directory, path2: HelperPointer)) is [var key]) && IsKey(text: key))
            ? new BuildArtifactStore(root: Path.Combine(path1: directory, path2: StoreName)).OpenPublished(artifactName: Entry, key: key)
            : null;

    /// <summary>Whether text spells a key of a CLI store: 32 lowercase hexadecimal digits.</summary>
    public static bool IsKey(string? text) => (text is { Length: 32 }) && text.All(predicate: char.IsAsciiHexDigitLower);

    // A worktree from before the launcher contract builds under every root its CLI could read.
    private const string LegacyInputs = "1\nbuild\nsrc\nlib\nbranding\n.editorconfig\n.gitattributes\n.gitignore\nCodeMetricsConfig.txt\n" +
        "Directory.Build.props\nDirectory.Build.targets\nDirectory.Build.rsp\nPuck.slnx\nglobal.json\nnuget.config\n";

    // Query the index and the worktree concurrently. The index already names every unchanged file by content.
    // Overlay the changed files with the same on-disk blob ids the build stamp uses, irrespective of whether
    // they are staged. A commit, a branch change and a different worktree can all leave these inputs identical.
    // (One `ls-files --modified --others` replaces both, but lacks status's threaded stat preload and runs slower.)
    public static async Task<CliSources> ReadAsync(string checkout, CancellationToken cancellationToken = default) {
        var manifest = Path.Combine(path1: checkout, path2: Inputs);
        var inputs = (File.Exists(path: manifest) ? File.ReadAllText(path: manifest) : LegacyInputs).ReplaceLineEndings(replacementText: "\n").TrimEnd().Split(separator: '\n');

        if ((inputs.Length < 2) || !int.TryParse(s: inputs[0], out var required) || (required < 1)) {
            throw new InvalidDataException(message: $"{checkout}/{Inputs} must name a launcher protocol and its build inputs.");
        }
        if (required > Protocol) {
            throw new InvalidOperationException(message: $"This checkout needs puck launcher protocol {required}, this launcher supports {Protocol}. Update the launcher from this checkout (docs/reference/cli.md#installing-the-checkouts-cli-on-path).");
        }
        var roots = inputs[1..];
        Task<string> Query(params string[] args) => Task.Run(function: () =>
            SourceTreeStamp.TryGit(checkout: checkout, arguments: ["--literal-pathspecs", .. args], stdout: out var text, reason: out var reason)
                ? text : throw new IOException(message: reason), cancellationToken: cancellationToken);

        var changes = Query(["status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=all", "--", .. roots]);
        var index = Query(["ls-files", "--stage", "-z", "--", .. roots]);
        var answers = await Task.WhenAll(changes, index).ConfigureAwait(continueOnCapturedContext: false);

        var files = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var entry in answers[1].Split(separator: '\0', options: StringSplitOptions.RemoveEmptyEntries)) {
            var tab = entry.IndexOf(value: '\t');

            if ((tab < 10) || (entry[tab - 1] != '0')) { throw new IOException(message: $"Unmerged CLI input in {checkout}: {entry}"); }
            files.Add(key: entry[(tab + 1)..], value: entry[7..(tab - 2)]);
        }
        // The index covers staged-only changes. Only the second status column can override it.
        var unstaged = string.Join(separator: '\0', values: answers[0].Split(separator: '\0').Where(predicate: static line =>
            (line.Length > 3) && (line[1] != ' ') && SourceTreeStamp.IsBuildInput(path: line[3..])));
        foreach (var change in SourceTreeStamp.ReadChanges(checkout: checkout, status: unstaged)) {
            if (change.Content == "absent") { files.Remove(key: change.Path); }
            else { files[change.Path] = change.Content; }
        }
        var listing = new StringBuilder(capacity: answers[1].Length);

        listing.Append(value: $"puck.cli.{Protocol} {RuntimeInformation.RuntimeIdentifier} CI={Environment.GetEnvironmentVariable(variable: "CI")}").Append(value: '\0');
        foreach (var path in files.Keys.Order(comparer: StringComparer.Ordinal)) {
            if (!SourceTreeStamp.IsBuildInput(path: path)) { continue; }
            listing.Append(value: path).Append(value: '\0').Append(value: files[path]).Append(value: '\0');
        }
        var digest = SHA256.HashData(source: Encoding.UTF8.GetBytes(s: listing.ToString()));

        return new CliSources(Checkout: checkout, CommonDirectory: CommonDirectoryOf(checkout: checkout), Key: Convert.ToHexStringLower(bytes: digest.AsSpan(start: 0, length: 16)));
    }
    // What `git rev-parse --git-common-dir` answers, read from the files it reads: a main checkout's .git directory, or
    // the commondir a linked worktree's gitdir names. A third git process would cost every launch more than the reads.
    private static string CommonDirectoryOf(string checkout) {
        var git = Path.Combine(path1: checkout, path2: ".git");

        if (Directory.Exists(path: git)) { return Path.GetFullPath(path: git); }
        var link = File.ReadAllText(path: git).Trim();

        if (!link.StartsWith(value: "gitdir:", comparisonType: StringComparison.Ordinal)) { throw new InvalidDataException(message: $"{git} names no gitdir."); }
        var directory = Path.GetFullPath(path: link["gitdir:".Length..].Trim(), basePath: checkout);
        var common = Path.Combine(path1: directory, path2: "commondir");

        return File.Exists(path: common) ? Path.GetFullPath(path: File.ReadAllText(path: common).Trim(), basePath: directory) : directory;
    }
}
