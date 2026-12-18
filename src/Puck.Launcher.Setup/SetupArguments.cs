using Puck.Abstractions;
using Puck.Assets;
using Puck.Confinement;
using Puck.Launcher.Release;

namespace Puck.Launcher.Setup;

/// <summary>What one run of the installer does.</summary>
public enum SetupAction {
    /// <summary>Installs a channel's newest release, or updates to it.</summary>
    Install,
    /// <summary>Removes an install and leaves the person's saves and logs.</summary>
    Uninstall,
    /// <summary>Collects the run logs into one file to send.</summary>
    Report,
    /// <summary>Exercises a private copy of the installed release.</summary>
    Check,
    /// <summary>Prints the usage.</summary>
    Help,
}
/// <summary>The installer's command line.</summary>
/// <param name="Action">What to do.</param>
/// <param name="Source">The channel tree's root (a URL or a directory), or <see langword="null"/> for the one the install
/// root follows, or the official release.</param>
/// <param name="Channel">The channel's name, or <see langword="null"/> for the one the root follows, or the official
/// one.</param>
/// <param name="InstallRoot">The install root's full path.</param>
/// <param name="Trust">The root key fingerprint a first install from any address but the official one requires.</param>
/// <param name="Test">Whether the channel is a test channel, which may be served over plain <c>http</c>.</param>
/// <param name="App">The application id the channel's manifests name.</param>
/// <param name="Data">The folder that holds the saves and logs, or <see langword="null"/> for the per-user Puck
/// folder.</param>
/// <param name="Release">The content pin of one exact signed manifest to install instead of the channel's newest, or
/// <see langword="null"/> for the newest.</param>
/// <param name="ReleaseSize">The byte length of <paramref name="Release"/>'s manifest; required with it.</param>
/// <param name="Start">The executable, without an extension, the laid stub starts from the installed version.</param>
/// <param name="Shortcuts">Whether a player install gets its icons.</param>
/// <param name="Window">Whether the install shows itself in a window although a script started it.</param>
/// <param name="Output">The file a report is written to, or <see langword="null"/> for a new one in the home
/// folder.</param>
/// <param name="Plays">Whether a windowed install starts the game when it is done: only a person's, who opened the
/// installer and named nothing. One told where to install, to make no icons or to start nothing is a script's, which
/// expects the installer to end and nothing to run after it.</param>
public sealed record SetupArguments(SetupAction Action, string? Source, string? Channel, string InstallRoot, string? Trust, bool Test, string App, string? Data,
    ContentPin? Release, long ReleaseSize, string Start, bool Shortcuts, bool Window, string? Output, bool Plays = true) {
    /// <summary>The application a channel's manifests name when none is given.</summary>
    public const string DefaultApp = "puck.world";
    /// <summary>The executable the stub starts when none is named.</summary>
    public const string DefaultStart = "Puck.World";
    /// <summary>The usage text.</summary>
    public const string Usage = """
        usage: Puck.Launcher.Setup                                  install Puck, or update the install it is run from
               Puck.Launcher.Setup --check [<file.json>]           exercise an isolated player and write its observations
               Puck.Launcher.Setup --report [<file>]                collect the logs into one file to send
               Puck.Launcher.Setup --uninstall                      remove Puck; your saves stay

        Another channel than the official one is named, with the fingerprint of its root key:
               Puck.Launcher.Setup <address> --channel <name> --trust <root key fingerprint> [--test]

          --to <folder>      the install root (default: where this installer lies, or the per-user Puck folder)
          --data <folder>    where the saves and logs go (default: the per-user Puck folder)
          --test             the channel is a test channel: plain http is accepted, and the install says it is a test
          --window           show a window, as a click does, although a script started this
          --no-shortcuts     make no icons and no Steam entry
          --no-start         start nothing when done

        Opened by clicking, it starts the game when it is done, or on SteamOS says where in Steam's library it is. It
        starts nothing when it was told where to install (--to, --data), to make no icons, or --no-start: a script's way.
          --app <id>, --start <executable>, --release <manifest pin> --release-size <bytes>
                             for hosting machines: the application, the executable the stub starts, one exact release

        Exit codes: 0 done, 1 failed, 2 a usage error, 3 checks blocked by missing prerequisites.
        """;

    /// <summary>Returns the install root a channel gets when the person names none: <c>player</c> for the official release and
    /// a folder of its own for any other channel, so one never replaces another.</summary>
    /// <param name="channel">The channel, or <see langword="null"/> for the official one.</param>
    /// <returns>The folder's path.</returns>
    public static string DefaultRoot(string? channel) => PuckUserDirectory.Resolve(name: (((channel is null) || string.Equals(a: channel, b: OfficialRelease.Current.Channel, comparisonType: StringComparison.OrdinalIgnoreCase))
        ? "player"
        : $"player-{channel.ToLowerInvariant()}"));
    /// <summary>Parses the command line.</summary>
    /// <param name="args">The arguments.</param>
    /// <param name="own">The channel this installer's file was handed out for, which an install that names no address
    /// follows.</param>
    /// <returns>The parsed arguments.</returns>
    /// <exception cref="ArgumentException">An option lacks its value, or an argument is unknown.</exception>
    public static SetupArguments Parse(IReadOnlyList<string> args, SetupChannel? own = null) {
        string? source = null, channel = null, to = null, trust = null, release = null, releaseSize = null, data = null, output = null;
        var action = SetupAction.Install;
        var app = DefaultApp;
        var start = DefaultStart;
        bool test = false, shortcuts = true, window = false, noStart = false;

        for (var index = 0; (index < args.Count); index++) {
            string Value() => (((index + 1) < args.Count) ? args[++index] : throw new ArgumentException(message: $"{args[index]} needs a value."));

            switch (args[index]) {
                case "--to": to = Value(); break;
                case "--channel": channel = Value(); break;
                case "--trust": trust = Value(); break;
                case "--test": test = true; break;
                case "--app": app = Value(); break;
                case "--data": data = Path.GetFullPath(path: Value()); break;
                case "--release": release = Value(); break;
                case "--release-size": releaseSize = Value(); break;
                case "--start": start = Value(); break;
                case "--window": window = true; break;
                case "--no-shortcuts": shortcuts = false; break;
                case "--no-start": noStart = true; break;
                case "--check" when ((action == SetupAction.Install) && (source is null)): action = SetupAction.Check; break;
                case "--uninstall" when (action == SetupAction.Install): action = SetupAction.Uninstall; break;
                case "--report" when (action == SetupAction.Install): action = SetupAction.Report; break;
                case "--help" or "-h" or "-?" when (action == SetupAction.Install): action = SetupAction.Help; break;
                case { } argument when (!argument.StartsWith(value: '-') && (action is SetupAction.Report or SetupAction.Check) && (output is null)): output = Path.GetFullPath(path: argument); break;
                case { } argument when (!argument.StartsWith(value: '-') && (action == SetupAction.Install) && (source is null)): source = argument; break;
                case { } argument: throw new ArgumentException(message: $"'{argument}' is not an argument this installer takes.");
            }
        }
        if ((own is not null) && (source is null) && (channel is null) && (trust is null)) { (source, channel, trust, test) = (own.Address, own.Channel, own.Trust, own.Test); }
        if ((channel is not null) && (!PortablePath.IsRelative(allowDirectories: false, path: channel) || !InstallLayout.IsPlainName(name: channel))) { throw new ArgumentException(message: $"--channel '{channel}' is not a channel's name."); }

        var folder = Path.TrimEndingDirectorySeparator(path: AppContext.BaseDirectory);
        var root = ((to is not null)
            ? Path.GetFullPath(path: to)
            : (File.Exists(path: Path.Combine(path1: folder, path2: ChannelSubscription.FileName)) ? folder : DefaultRoot(channel: channel)));

        ContentPin? pin = null;
        var size = 0L;

        if ((release is null) != (releaseSize is null)) { throw new ArgumentException(message: "--release and --release-size name one manifest together."); }
        if (release is not null) {
            if (!ContentPin.TryParse(pin: out var parsed, text: release)) { throw new ArgumentException(message: $"--release '{release}' is not a content pin."); }
            if (!long.TryParse(s: releaseSize, provider: System.Globalization.CultureInfo.InvariantCulture, result: out size) || (size <= 0)) {
                throw new ArgumentException(message: $"--release-size '{releaseSize}' is not a byte count.");
            }
            pin = parsed;
        }
        if (!InstallLayout.IsPlainName(name: start)) { throw new ArgumentException(message: $"--start '{start}' is not an executable name."); }
        return new SetupArguments(Action: action, App: app, Channel: channel, Data: data, InstallRoot: root, Output: output, Plays: ((action == SetupAction.Install) && !noStart && (to is null) && (data is null) && shortcuts), Release: pin, ReleaseSize: size, Shortcuts: shortcuts,
            Source: source, Start: start, Test: test, Trust: trust, Window: window);
    }
}
