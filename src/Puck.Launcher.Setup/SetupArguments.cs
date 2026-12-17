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
/// <param name="Steam">Whether the install is also added to the Steam library, where the system offers a way.</param>
/// <param name="Output">The file a report is written to, or <see langword="null"/> for a new one in the home
/// folder.</param>
public sealed record SetupArguments(SetupAction Action, string? Source, string? Channel, string InstallRoot, string? Trust, bool Test, string App, string? Data,
    ContentPin? Release, long ReleaseSize, string Start, bool Shortcuts, bool Steam, string? Output) {
    /// <summary>The application a channel's manifests name when none is given.</summary>
    public const string DefaultApp = "puck.world";
    /// <summary>The executable the stub starts when none is named.</summary>
    public const string DefaultStart = "Puck.World";

    /// <summary>The usage text.</summary>
    public const string Usage = """
        usage: Puck.Launcher.Setup                                  install Puck, or update the install it is run from
               Puck.Launcher.Setup --report [<file>]                collect the logs into one file to send
               Puck.Launcher.Setup --uninstall                      remove Puck; your saves stay

        Another channel than the official one is named, with the fingerprint of its root key:
               Puck.Launcher.Setup <address> --channel <name> --trust <root key fingerprint> [--test]

          --to <folder>      the install root (default: where this installer lies, or the per-user Puck folder)
          --data <folder>    where the saves and logs go (default: the per-user Puck folder)
          --test             the channel is a test channel: plain http is accepted, and the install says it is a test
          --steam            also add Puck to the Steam library (SteamOS)
          --no-shortcuts     make no icons
          --app <id>, --start <executable>, --release <manifest pin> --release-size <bytes>
                             for hosting machines: the application, the executable the stub starts, one exact release

        Exit codes: 0 done, 1 nothing could be installed, removed or collected, 2 a usage error.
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
    /// <returns>The parsed arguments.</returns>
    /// <exception cref="ArgumentException">An option lacks its value, or an argument is unknown.</exception>
    public static SetupArguments Parse(IReadOnlyList<string> args) {
        string? source = null, channel = null, to = null, trust = null, release = null, releaseSize = null, data = null, output = null;
        var action = SetupAction.Install;
        var app = DefaultApp;
        var start = DefaultStart;
        bool test = false, shortcuts = true, steam = false;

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
                case "--steam": steam = true; break;
                case "--no-shortcuts": shortcuts = false; break;
                case "--uninstall": action = SetupAction.Uninstall; break;
                case "--report": action = SetupAction.Report; break;
                case "--help" or "-h" or "-?": action = SetupAction.Help; break;
                case { } argument when !argument.StartsWith(value: '-') && (action == SetupAction.Report) && (output is null): output = Path.GetFullPath(path: argument); break;
                case { } argument when !argument.StartsWith(value: '-') && (action == SetupAction.Install) && (source is null): source = argument; break;
                case { } argument: throw new ArgumentException(message: $"'{argument}' is not an argument this installer takes.");
            }
        }
        if ((channel is not null) && (!PortablePath.IsRelative(allowDirectories: false, path: channel) || !InstallLayout.IsPlainName(name: channel))) { throw new ArgumentException(message: $"--channel '{channel}' is not a channel's name."); }

        var own = Path.TrimEndingDirectorySeparator(path: AppContext.BaseDirectory);
        var root = (to is not null)
            ? Path.GetFullPath(path: to)
            : (File.Exists(path: Path.Combine(path1: own, path2: ChannelSubscription.FileName)) ? own : DefaultRoot(channel: channel));

        ContentPin? pin = null;
        long size = 0;

        if ((release is null) != (releaseSize is null)) { throw new ArgumentException(message: "--release and --release-size name one manifest together."); }
        if (release is not null) {
            if (!ContentPin.TryParse(pin: out var parsed, text: release)) { throw new ArgumentException(message: $"--release '{release}' is not a content pin."); }
            if (!long.TryParse(s: releaseSize, provider: System.Globalization.CultureInfo.InvariantCulture, result: out size) || (size <= 0)) {
                throw new ArgumentException(message: $"--release-size '{releaseSize}' is not a byte count.");
            }
            pin = parsed;
        }
        if (!InstallLayout.IsPlainName(name: start)) { throw new ArgumentException(message: $"--start '{start}' is not an executable name."); }
        return new SetupArguments(Action: action, App: app, Channel: channel, Data: data, InstallRoot: root, Output: output, Release: pin, ReleaseSize: size, Shortcuts: shortcuts, Source: source,
            Start: start, Steam: steam, Test: test, Trust: trust);
    }
}
