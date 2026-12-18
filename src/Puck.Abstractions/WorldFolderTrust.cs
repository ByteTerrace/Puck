using Puck.Confinement;
using Puck.Maths;

namespace Puck.Abstractions;

/// <summary>
/// The one owner of what a world folder may do on this machine: load native code, have its sources built, open a network
/// listener, and write where. A world is data its reader may have downloaded, so nothing in one (its documents, the files
/// beside it, the directory a person happened to start in) ever widens these answers. They come only from where the
/// running engine itself sits, from what the person named on a command line or in a host's own configuration, and from the
/// checkouts the person enrolled. Every host and the CLI ask here, and a refusal says what to do to allow it.
/// </summary>
/// <remarks>
/// <para>A <em>checkout</em> is a directory holding <c>Puck.slnx</c>. It is enrolled when it shares its git repository with
/// the checkout the running engine was built in, whose code the person already runs, or when the person enrolled that
/// repository (<see cref="Enroll"/>, which <c>puck setup</c> calls, and which a build that leaves its checkout calls for the
/// checkout it came from). Every worktree of an enrolled repository is enrolled, new ones included, because git itself
/// records each worktree inside the repository: a folder that only claims to be one is not listed there
/// (<see cref="RepositoryOf"/>). Nothing here starts git, which would read the folder's own configuration.</para>
/// </remarks>
public sealed class WorldFolderTrust {
    private const string SolutionName = "Puck.slnx";
    private const string GitName = ".git";

    /// <summary>The directory native extensions install under, one subdirectory each.</summary>
    public const string ExtensionsDirectoryName = "extensions";

    /// <summary>Live image sources the person enabled for this run. Neither a document, a live edit nor a
    /// seat's control of a screen grants access. The default value gives the host no device backends.</summary>
    /// <param name="Camera">Whether to enumerate and open physical cameras.</param>
    /// <param name="Desktop">Whether to capture windows and monitors.</param>
    public readonly record struct LiveCapture(bool Camera, bool Desktop) {
        /// <summary>Gets the refusal for camera sources, or null when allowed.</summary>
        public string? CameraRefusal => (Camera ? null : "camera access is off. To allow it for this run, start with --allow-camera");
        /// <summary>Gets the refusal for window and monitor sources, or null when allowed.</summary>
        public string? DesktopRefusal => (Desktop ? null : "window and monitor capture is off. To allow it for this run, start with --allow-desktop-capture");
    }

    private readonly string m_engineDirectory;
    private readonly string m_enrolments;
    private readonly string m_ownWorlds;
    private readonly string? m_engineCheckout;
    private readonly string? m_engineRepository;

    /// <summary>Initializes a new instance of the <see cref="WorldFolderTrust"/> class.</summary>
    /// <param name="engineDirectory">The directory the running engine's assemblies sit in.</param>
    /// <param name="enrolments">The per-user directory holding one file per enrolled repository.</param>
    /// <param name="ownWorlds">The folder a person's own copies of worlds go in, which a refused write names.</param>
    /// <exception cref="ArgumentException">An argument is <see langword="null"/>, empty or white space.</exception>
    public WorldFolderTrust(string engineDirectory, string enrolments, string ownWorlds) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: engineDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: enrolments);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: ownWorlds);

        m_engineDirectory = FullDirectory(path: engineDirectory);
        m_enrolments = FullDirectory(path: enrolments);
        m_ownWorlds = FullDirectory(path: ownWorlds);
        // The engine was built in the checkout above it, or published into that repository's own git directory, where the
        // CLI's builds are kept.
        for (var directory = m_engineDirectory; (directory is not null); directory = Path.GetDirectoryName(path: directory)) {
            if (IsCheckout(directory: directory)) {
                m_engineCheckout = directory;
                m_engineRepository = RepositoryOf(checkout: directory);
                break;
            }
            if (string.Equals(a: Path.GetFileName(path: directory), b: GitName, comparisonType: PuckPaths.Comparison) && File.Exists(path: Path.Combine(path1: directory, path2: "HEAD"))) {
                m_engineRepository = directory;
                break;
            }
        }
    }

    /// <summary>Gets this process's answers: the engine is the one running, and the enrolments and own worlds are the
    /// user's.</summary>
    public static WorldFolderTrust Process { get; } = new(
        engineDirectory: AppContext.BaseDirectory,
        enrolments: PuckUserDirectory.Resolve(name: "checkouts"),
        ownWorlds: PuckUserDirectory.OwnWorlds
    );

    /// <summary>Gets the root for the host's configuration files, including the HTTP server's endpoint settings.
    /// Set this before creating a builder, which otherwise loads appsettings.json from the working directory.</summary>
    public string HostContentRoot => m_engineDirectory;

    /// <summary>Opens the committed payload of the engine's own installed version. A package path,
    /// a checkout enrolment and the contents of a world folder never select that version.</summary>
    /// <returns>The release file checks, or null outside an admitted installation or during an update.</returns>
    public ReleaseFiles? OpenRelease() {
        var parent = Path.GetDirectoryName(m_engineDirectory);
        if (parent is null || !string.Equals(Path.GetFileName(parent), InstallLayout.VersionsDirectoryName, InstallLayout.NameComparison) ||
            Path.GetDirectoryName(parent) is not { } root || !File.Exists(Path.Combine(m_engineDirectory, InstallRecord.FileName))) {
            return null;
        }
        var version = Path.GetFileName(m_engineDirectory);
        var registration = InstallRegistration.Process;
        if (ReferenceEquals(this, Process) && registration?.Version != version) { return null; }
        using var install = InstallTransaction.TryBegin(root);
        if (install?.ReadRecord(version) is not { } record ||
            (ReferenceEquals(this, Process) && registration?.Root != install.Root.Identity) ||
            (!string.Equals(install.Policy.Current, version, InstallLayout.NameComparison) && !install.IsProven(version, record)) ||
            install.Policy.Refusal(version, record.StateGeneration, [record.PayloadPin]) is not null) {
            return null;
        }
        using var versions = install.Root.Child(InstallLayout.VersionsDirectoryName);
        return versions?.Child(version) is { } held ? new ReleaseFiles(held, record) : null;
    }

    /// <summary>Checks the bytes actually read against the installer's payload pins under the held version.
    /// A link cannot substitute another folder, even one holding a copy of the release.</summary>
    public sealed class ReleaseFiles : IDisposable {
        private readonly ConfinedDirectory m_version;
        private readonly HashSet<string> m_files;

        internal ReleaseFiles(ConfinedDirectory version, InstallRecord record) {
            m_version = version;
            m_files = new(record.Files, StringComparer.Ordinal);
        }

        private FileStream? Open(string path) {
            var relative = PuckPaths.Relative(m_version.Path, path);
            if (!relative.StartsWith("worlds/", StringComparison.Ordinal)) { return null; }
            using var directory = m_version.Descend(Path.GetDirectoryName(relative)!, create: false);
            return directory?.OpenRead(Path.GetFileName(relative));
        }

        /// <summary>Reads a shipped product once, retaining exactly the bytes checked.</summary>
        /// <param name="path">The product beside the document.</param>
        /// <returns>The verified product or empty memory on a miss.</returns>
        public ReadOnlyMemory<byte> Read(string path) {
            using var file = Open(path);
            if (file is null || file.Length > Array.MaxLength) { return default; }
            var bytes = Memory.OwnedBuffer<byte>.Detached((int)file.Length);
            file.ReadExactly(bytes.Span);
            return m_files.Contains("sha256/" + ContentDigest.HexOf(bytes.Span)) ? bytes : default;
        }

        /// <summary>Checks a document without retaining its bytes.</summary>
        /// <param name="path">The document path.</param>
        /// <param name="digest">The expected lowercase SHA-256 digest.</param>
        /// <returns>Whether the installer and the current bytes both agree with the digest.</returns>
        public bool Matches(string path, string digest) {
            if (!m_files.Contains("sha256/" + digest)) { return false; }
            using var file = Open(path);
            return file is not null && ContentDigest.HexOf(file) == digest;
        }

        /// <inheritdoc/>
        public void Dispose() => m_version.Dispose();
    }

    /// <summary>Returns the directories native extensions load from. Those a person named are searched alone. Otherwise they
    /// are <see cref="ExtensionsDirectoryName"/> beside the engine, in the checkout the engine was built in, and in the
    /// checkout holding <paramref name="workingIn"/> when that checkout is enrolled. The current directory is never one of
    /// them on its own account.</summary>
    /// <param name="named">The extensions directories the person named, or none.</param>
    /// <param name="workingIn">A directory whose checkout a command works on, or <see langword="null"/> for a host that
    /// works on none.</param>
    /// <returns>The distinct full paths, whether or not they exist.</returns>
    public IReadOnlyList<string> ExtensionDirectories(IReadOnlyCollection<string> named, string? workingIn = null) {
        ArgumentNullException.ThrowIfNull(argument: named);

        var directories = new List<string>(collection: named);

        if (named.Count == 0) {
            directories.Add(item: Path.Combine(path1: m_engineDirectory, path2: ExtensionsDirectoryName));
            if (m_engineCheckout is not null) { directories.Add(item: Path.Combine(path1: m_engineCheckout, path2: ExtensionsDirectoryName)); }
            if ((workingIn is not null) && (EnrolledCheckoutHolding(path: workingIn) is { } checkout)) { directories.Add(item: Path.Combine(path1: checkout, path2: ExtensionsDirectoryName)); }
        }
        return [.. directories.Select(selector: FullDirectory).Distinct(comparer: PuckPaths.Comparer)];
    }
    /// <summary>Decides whether the engine may build a source tree, which runs whatever its build scripts say. Only a tree
    /// at the top of an enrolled checkout may be built.</summary>
    /// <param name="sources">The source tree, such as a checkout's <c>wasm</c> directory.</param>
    /// <param name="refusal">Why it may not, and how to allow it; empty when it may.</param>
    /// <returns><see langword="true"/> when it may be built.</returns>
    public bool MayBuild(string sources, out string refusal) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: sources);

        var tree = FullDirectory(path: sources);

        if ((Path.GetDirectoryName(path: tree) is { } folder) && IsEnrolled(checkout: folder)) {
            refusal = string.Empty;

            return true;
        }
        refusal = $"building '{PuckPaths.Slashed(path: tree)}' would run that folder's own build scripts, and it is not part of a Puck checkout you enrolled; if it is your checkout, run 'puck setup' in it";

        return false;
    }
    /// <summary>Decides the endpoint a host listens on. Only an endpoint the person allowed is opened; one a world document
    /// asks for is a request, which the host reports when nobody allowed it.</summary>
    /// <param name="allowed">The endpoint the person's launch options or host configuration name, or
    /// <see langword="null"/>.</param>
    /// <param name="asked">The endpoint the world document asks for, or <see langword="null"/>.</param>
    /// <param name="howToAllow">What the person writes to allow <paramref name="asked"/>.</param>
    /// <returns>The endpoint to open, and the report of a request nobody allowed.</returns>
    public static WorldListener Listener(string? allowed, string? asked, string howToAllow) => new(
        Endpoint: ((allowed is { Length: > 0 }) ? allowed : null),
        Withheld: (((allowed is not { Length: > 0 }) && (asked is { Length: > 0 }))
            ? $"[world.listen: not opened: this world asks for network connections on {asked}, which no one allowed; to allow them, {howToAllow}]"
            : null)
    );
    /// <summary>Decides whether a save may write a file. A file inside an installed release may not be written: an update
    /// replaces the release's folder and a later one deletes it, with whatever was saved there.</summary>
    /// <param name="path">The file a save would write.</param>
    /// <param name="refusal">Why it may not, and where the person's own copy would go; empty when it may.</param>
    /// <returns><see langword="true"/> when it may be written.</returns>
    /// <exception cref="IOException">A link in the path cannot be followed.</exception>
    /// <exception cref="UnauthorizedAccessException">A link in the path cannot be read.</exception>
    public bool MayWrite(string path, out string refusal) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: path);

        if (InstallLayout.VersionHolding(path: path) is not { } installed) {
            refusal = string.Empty;

            return true;
        }
        refusal = $"nothing was written: '{PuckPaths.Normalize(path: path)}' is part of the installed release {installed.Version}, and an update deletes what is saved there; your own copy would go at '{PuckPaths.Normalize(path: Path.Combine(path1: m_ownWorlds, path2: installed.RelativePath))}'";

        return false;
    }
    /// <summary>Returns whether a directory is an enrolled checkout.</summary>
    /// <param name="checkout">The directory holding the checkout's <c>Puck.slnx</c>.</param>
    /// <returns><see langword="true"/> when it is a checkout whose repository is enrolled.</returns>
    public bool IsEnrolled(string checkout) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: checkout);

        var root = FullDirectory(path: checkout);

        if (!IsCheckout(directory: root)) { return false; }

        var repository = RepositoryOf(checkout: root);

        return (PuckPaths.Comparer.Equals(x: repository, y: m_engineRepository) || IsRecorded(repository: repository));
    }
    /// <summary>Enrolls a checkout's repository for this user, and so every worktree of it. Only a person's own act may
    /// reach this: no document, peer or file beside a world does. It also drops the records of repositories that are gone,
    /// so whatever is unpacked at such a path later is not trusted for what once stood there.</summary>
    /// <param name="checkout">The directory holding the checkout's <c>Puck.slnx</c>.</param>
    /// <returns>The enrolled repository: its git directory, or the checkout itself when it has none.</returns>
    /// <exception cref="ArgumentException"><paramref name="checkout"/> holds no <c>Puck.slnx</c>.</exception>
    /// <exception cref="IOException">The enrolment cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The enrolment cannot be written.</exception>
    public string Enroll(string checkout) {
        var root = FullDirectory(path: checkout);

        if (!IsCheckout(directory: root)) { throw new ArgumentException(message: $"'{root}' holds no {SolutionName}, so it is no checkout to enroll.", paramName: nameof(checkout)); }

        var repository = RepositoryOf(checkout: root);

        if (!IsRecorded(repository: repository)) {
            _ = Directory.CreateDirectory(path: m_enrolments);
            AtomicFile.WriteAllText(contents: $"{PuckPaths.Normalize(path: repository)}\n", path: RecordOf(repository: repository));
        }
        foreach (var record in Directory.EnumerateFiles(path: m_enrolments)) {
            if (!AtomicFile.IsTemporary(path: record) && !Directory.Exists(path: File.ReadAllText(path: record).Trim())) { File.Delete(path: record); }
        }
        return PuckPaths.Normalize(path: repository);
    }
    /// <summary>Withdraws a checkout's repository from the user's enrolments. The checkout the running engine was built in
    /// stays enrolled, since its code is what is running.</summary>
    /// <param name="checkout">The checkout's directory.</param>
    /// <exception cref="IOException">The enrolment cannot be removed.</exception>
    /// <exception cref="UnauthorizedAccessException">The enrolment cannot be removed.</exception>
    public void Withdraw(string checkout) {
        var record = RecordOf(repository: RepositoryOf(checkout: FullDirectory(path: checkout)));

        if (File.Exists(path: record)) { File.Delete(path: record); }
    }

    private string? EnrolledCheckoutHolding(string path) {
        for (var directory = FullDirectory(path: path); (directory is not null); directory = Path.GetDirectoryName(path: directory)) {
            if (IsCheckout(directory: directory)) { return (IsEnrolled(checkout: directory) ? directory : null); }
        }
        return null;
    }
    private bool IsRecorded(string repository) {
        try {
            return PuckPaths.Comparer.Equals(x: FullDirectory(path: File.ReadAllText(path: RecordOf(repository: repository)).Trim()), y: repository);
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or ArgumentException)) {
            return false;
        }
    }
    private string RecordOf(string repository) => Path.Combine(path1: m_enrolments, path2: IdentityKeyBuilder.HexOfText(text: PuckPaths.Key(path: repository)));

    // The repository a checkout belongs to: its own .git directory, the repository a linked worktree's .git file names, or
    // the checkout itself when neither holds. A worktree counts only when the repository names it back, as git's own
    // record of it does (<repository>/worktrees/<name>/gitdir): writing that takes access to the repository, so a folder
    // whose .git file merely points at someone's repository stays a repository of its own. A .git that is a link is not
    // followed, for the same reason.
    private static string RepositoryOf(string checkout) {
        var git = Path.Combine(path1: checkout, path2: GitName);

        try {
            if (!Path.Exists(path: git) || File.GetAttributes(path: git).HasFlag(flag: FileAttributes.ReparsePoint)) { return checkout; }
            if (Directory.Exists(path: git)) { return git; }

            const string Prefix = "gitdir:";

            var link = File.ReadAllText(path: git).Trim();

            if (!link.StartsWith(comparisonType: StringComparison.Ordinal, value: Prefix)) { return checkout; }

            var record = Path.GetFullPath(basePath: checkout, path: link[Prefix.Length..].Trim());
            var worktrees = Path.GetDirectoryName(path: record);

            if (!string.Equals(a: Path.GetFileName(path: worktrees), b: "worktrees", comparisonType: StringComparison.Ordinal)) { return checkout; }

            var named = Path.GetFullPath(basePath: record, path: File.ReadAllText(path: Path.Combine(path1: record, path2: "gitdir")).Trim());

            return (PuckPaths.Comparer.Equals(x: named, y: git) ? Path.GetDirectoryName(path: worktrees)! : checkout);
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or ArgumentException)) {
            return checkout;
        }
    }
    private static bool IsCheckout(string directory) => File.Exists(path: Path.Combine(path1: directory, path2: SolutionName));
    private static string FullDirectory(string path) => Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: path));
}
/// <summary>What a host does about a network listener (<see cref="WorldFolderTrust.Listener"/>).</summary>
/// <param name="Endpoint">The endpoint to open, or <see langword="null"/> to open none.</param>
/// <param name="Withheld">The line saying what the world asked for and how to allow it, or <see langword="null"/> when no
/// request was withheld.</param>
public readonly record struct WorldListener(string? Endpoint, string? Withheld);
