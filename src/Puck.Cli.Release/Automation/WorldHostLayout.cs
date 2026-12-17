namespace Puck.Cli.Automation;

/// <summary>The layout of a host release (<c>puck assemble host</c>) and of the hosting machine that installs one.
/// A host release is an install payload like a player build's: the CLI, which carries the silo, published with its own
/// runtime at the version's root, its launcher in <c>launcher/</c>, the packages the hosted worlds read in
/// <see cref="WorldsDirectory"/> (each in its authored layout, as a player build ships them) with the composed hosted
/// documents in the primary package's directory (<see cref="DocumentDirectory"/>), and its world extensions in
/// <see cref="ExtensionsDirectory"/>. Every path a step names inside an installed version comes from here.</summary>
public static class WorldHostLayout {
    /// <summary>The release channel a host release is published on.</summary>
    public const string Channel = "server";
    /// <summary>The application id a host release's manifest names.</summary>
    public const string App = "puck.world.host";
    /// <summary>The CLI executable at a version's root, without an extension: the one program a hosting machine runs.</summary>
    public const string Executable = "puck";
    /// <summary>The directory, relative to an installed version, holding the packages the hosted worlds read, each at
    /// <c>worlds/&lt;package&gt;</c> as authored, so the relative paths a document names (<c>../gallery/cartridges/…</c>)
    /// resolve as they do in the repository.</summary>
    public const string WorldsDirectory = "worlds";
    /// <summary>The directory, relative to an installed version, holding its world extensions, one directory each. The
    /// CLI and the silo discover it beside their own assemblies
    /// (<see cref="Puck.Abstractions.WorldFolderTrust.ExtensionDirectories"/>).</summary>
    public const string ExtensionsDirectory = "extensions";
    /// <summary>The TLS front's executable, relative to an installed version, when the release carries one.</summary>
    public const string TlsFrontExecutable = "tls/caddy";

    /// <summary>The install root a hosting machine installs its host release into.</summary>
    public const string InstallRoot = "/opt/puck/world";
    /// <summary>The root-only directory holding the machine's host configuration and the files its services load as
    /// systemd credentials.</summary>
    public const string ConfigurationDirectory = "/etc/puck";
    /// <summary>The system account every Puck service on a hosting machine runs as; it owns the install root.</summary>
    public const string Account = "puck";
    /// <summary>The silo's state directory, a systemd <c>StateDirectory</c>.</summary>
    public const string SiloStateDirectory = "/var/lib/puck-world";
    /// <summary>The TLS front's and its state keeper's shared state directory, a systemd <c>StateDirectory</c>.</summary>
    public const string TlsStateDirectory = "/var/lib/puck-tls";
    /// <summary>The lock every delayed effect on a hosting machine holds across its guard and the effect.</summary>
    public const string ReleaseLock = "/run/puck-world-release.lock";
    /// <summary>The silo's systemd unit.</summary>
    public const string SiloUnit = "puck-world.service";
    /// <summary>The TLS front's systemd unit.</summary>
    public const string TlsUnit = "puck-tls.service";
    /// <summary>The TLS state keeper's systemd unit.</summary>
    public const string TlsKeeperUnit = "puck-tls-keeper.service";
    /// <summary>The stable path of the installed CLI, a link to the current version's <see cref="Executable"/>, which
    /// the units and a controller's guest commands run.</summary>
    public const string HostExecutable = "/usr/local/bin/puck";

    /// <summary>Gets the directory, relative to an installed version, of the official world's package: the composed hosted
    /// documents' directory every silo document a host runs names as its <c>documentDirectory</c>, resolved against the
    /// version directory, the service's working directory (<see cref="DocumentDirectory"/> of
    /// <see cref="CliPaths.OfficialWorld"/>).</summary>
    public static string OfficialDocumentDirectory => DocumentDirectory(primary: CliPaths.OfficialWorld);

    /// <summary>Returns the directory, relative to an installed version, that holds the composed hosted documents of a
    /// primary world's package: the asset layout their relative paths resolve against.</summary>
    /// <param name="primary">The primary world's asset package folder.</param>
    /// <returns>The directory, forward-slashed.</returns>
    public static string DocumentDirectory(string primary) => $"{WorldsDirectory}/{Path.GetFileName(path: Path.TrimEndingDirectorySeparator(path: primary))}";

    /// <summary>The usage line an installed CLI's help prints for a verb it knows, which tells a controller whether a
    /// retained host release predates that verb's name.</summary>
    /// <param name="verb">The verb.</param>
    /// <returns>The usage line's text.</returns>
    public static string UsageOf(string verb) => $"{CliHelp.ToolName} {verb} [command]";
    /// <summary>Returns the POSIX shell function <c>puck_silo</c>, which runs one of the installed CLI's silo programs
    /// (<c>puck_silo status</c>, <c>puck_silo request …</c>, <c>puck_silo install</c>) through
    /// <paramref name="executable"/>. A host release built before the CLI named them <c>silo</c> answers to
    /// <c>world host</c>, with <c>status</c> spelled <c>probe</c>; a deployment group retains such a release, and a
    /// controller sends guest commands to the workers that run it, until every group has rolled past it. So the function
    /// asks the installed CLI's own help which spelling it knows (<see cref="UsageOf"/>). Its fallback is deleted once no
    /// retained release predates <c>silo</c>.</summary>
    /// <param name="executable">The installed CLI (<see cref="HostExecutable"/>), or the launcher stub that starts it.</param>
    /// <returns>The function's definition, on one line.</returns>
    public static string SiloFunction(string executable) =>
        $"puck_silo() {{ if '{executable}' silo --help </dev/null 2>/dev/null | grep -qF '{UsageOf(verb: "silo")}'; then '{executable}' silo \"$@\"; else program=$1; shift; if [ \"$program\" = status ]; then program=probe; fi; '{executable}' world host \"$program\" \"$@\"; fi; }}";
    /// <summary>Returns the arguments an installed engine runs one qualification leg with. A host release built before the
    /// CLI named the verb <c>deployment</c> answers to <c>world release exercise</c>, and a deployment's source release
    /// can be one until every group has rolled past it, so the engine's own help says which it knows
    /// (<see cref="UsageOf"/>). The fallback is deleted once no retained release predates <c>deployment</c>.</summary>
    /// <param name="help">The engine's standard output for <c>deployment --help</c>.</param>
    /// <returns>The verb's words, <c>deployment exercise</c> or the older spelling.</returns>
    public static string[] ExerciseVerb(string help) => (help.Contains(value: UsageOf(verb: "deployment"), comparisonType: StringComparison.Ordinal)
        ? ["deployment", "exercise"]
        : ["world", "release", "exercise"]);

    /// <summary>Returns the directory systemd exposes a unit's credentials in.</summary>
    /// <param name="unit">The unit's name.</param>
    /// <returns>The credentials directory.</returns>
    public static string CredentialsDirectory(string unit) => $"/run/credentials/{unit}";
}
