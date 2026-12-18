using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Puck.Confinement;
using Puck.Launcher;
using Puck.Launcher.Release;
using Puck.Launcher.Setup;

// Installs or updates a player build from a release channel into an install root, through the ordinary update chain:
// the channel's signed manifest is verified against the anchor the root pinned, its files are staged by content pin and
// the release record names the new version current. The stub the release carries is then laid beside the record, so the
// stub starts the installed version from then on. Opened by clicking, it shows a window, makes the icons, puts the game
// into the Steam library where the system can, and opens it. The same program takes the install away again and collects
// its logs.
SetupArguments arguments;
try {
    // A file handed out for one channel installs that channel when it is opened without a word.
    arguments = SetupArguments.Parse(args: args, own: SetupChannel.Read(path: Environment.ProcessPath));
} catch (ArgumentException exception) {
    Console.Error.WriteLine(value: $"setup: {exception.Message}");
    Console.Error.WriteLine(value: SetupArguments.Usage);
    return 2;
}
if (arguments.Action == SetupAction.Help) {
    Console.Out.WriteLine(value: SetupArguments.Usage);
    return 0;
}
var root = arguments.InstallRoot;
var hasSubscription = ChannelSubscription.TryLoad(error: out var loadError, installRoot: root, subscription: out var pinned);
var channel = (pinned?.Channel ?? (arguments.Channel ?? OfficialRelease.Current.Channel));
var configuration = SetupInstall.Configure(channel: channel, data: arguments.Data, installRoot: root, start: arguments.Start);
// What the icons, the Steam library and the messages call the install. A test says so everywhere a person meets it.
var name = ((pinned?.Test ?? arguments.Test) ? $"Puck ({channel}, a test)" : (string.Equals(a: channel, b: OfficialRelease.Current.Channel, comparisonType: StringComparison.OrdinalIgnoreCase) ? "Puck" : $"Puck ({channel})"));
try {
    return (arguments.Action switch {
        SetupAction.Check => await InstalledCheck.RunAsync(arguments: arguments),
        SetupAction.Report => Report(),
        SetupAction.Uninstall => Uninstall(),
        _ => await InstallAsync(),
    });
} catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidDataException)) {
    Console.Error.WriteLine(value: $"setup: {exception.Message}");
    return 1;
}
int Report() {
    var (path, logs) = SetupReport.Write(installRoot: root, logs: (configuration.LogsDirectory ?? PlayerBuildLayout.RunLogsDirectory(channel: channel, data: arguments.Data)), output: arguments.Output);

    Console.Out.WriteLine(value: $"setup: {path} holds the last {logs} log(s) and no saves, keys or passwords. Send that file.");
    return 0;
}
int Uninstall() {
    if (SetupInstall.Remove(installRoot: root) is { } refusal) {
        Console.Error.WriteLine(value: $"setup: {refusal}.");
        return 1;
    }
    if (arguments.Shortcuts) { SetupShortcuts.Remove(installRoot: root, name: name); }
    // What the install made on this machine goes with it: the next install makes it again.
    if ((configuration.CachesDirectory is { } caches) && Directory.Exists(path: caches)) { Puck.Confinement.ConfinedDirectory.RemoveTree(path: caches); }
    Console.Out.WriteLine(value: $"setup: {name} is removed from {root}.");
    if (configuration.SavesDirectory is { } saves) { Console.Out.WriteLine(value: $"setup: your characters, worlds and settings are still in {saves}; a new install of the same channel finds them there. Delete that folder to remove them too."); }
    return 0;
}
async Task<int> InstallAsync() {
    using var log = RunLog.Open(directory: configuration.LogsDirectory, name: "setup");
    using var cancel = new CancellationTokenSource();
    using var window = SetupWindow.Open(arguments: arguments, cancel: cancel);

    void Say(string line) {
        window.Say(text: line);
        log.Write(line: line);
    }
    int Refuse(string line, int code) {
        log.Write(line: line);
        window.Fail(text: line);
        return code;
    }

    ChannelSubscription subscription;

    if (hasSubscription) {
        if (((arguments.Source is { } named) && !string.Equals(a: named.TrimEnd(trimChar: '/'), b: pinned!.Source.TrimEnd(trimChar: '/'), comparisonType: StringComparison.Ordinal)) ||
            ((arguments.Channel is { } other) && !string.Equals(a: other, b: pinned!.Channel, comparisonType: StringComparison.Ordinal))) {
            // The same test channel moves with the machine that serves it. The key the root pinned is what makes it the
            // same, and only for a test: an official install never takes another address.
            if (!pinned!.Test || !arguments.Test || (arguments.Source is null) || ((arguments.Channel ?? pinned.Channel) != pinned.Channel) || !string.Equals(a: arguments.Trust, b: pinned.TrustAnchor.Domain, comparisonType: StringComparison.OrdinalIgnoreCase)) {
                return Refuse(code: 2, line: $"{root} already follows {pinned.Source} ({pinned.Channel}); install another channel into another folder.");
            }
            pinned = (pinned with { Source = arguments.Source.TrimEnd(trimChar: '/') });
            pinned.Write(installRoot: root);
            Say(line: $"The test channel is now read from {pinned.Source}.");
        }
        subscription = pinned!;
    } else if (loadError is not null) {
        return Refuse(code: 2, line: $"{Path.Combine(path1: root, path2: ChannelSubscription.FileName)} could not be read: {loadError}");
    } else {
        var (subscribed, refusal) = await SetupTrust.SubscribeAsync(arguments: arguments, cancellationToken: CancellationToken.None, official: OfficialRelease.Current);

        if (subscribed is null) { return Refuse(code: 1, line: refusal!); }
        subscription = subscribed;
        subscription.Write(installRoot: root);
        Say(line: $"{root} now follows {subscription.Source} ({subscription.Channel}{(subscription.Test ? ", a test channel and not the official release" : string.Empty)}), pinned to root key {subscription.TrustAnchor.Domain}.");
    }

    var current = (ReleasePolicy.ReadUnlocked(installRoot: root).Current ?? "0.0.0");
    var services = new ServiceCollection();
    var channelSource = subscription.ToReleaseSource(httpClient: HttpReleaseSource.SharedClient);

    services.AddSelfUpdate(
        options: new UpdateOptions(App: arguments.App, CacheRoot: root, Channel: subscription.Channel, InstalledVersion: current, Progress: window, TrustAnchor: subscription.TrustAnchor),
        releaseSource: ((arguments.Release is { } release) ? new PinnedReleaseSource(inner: channelSource, length: arguments.ReleaseSize, pin: release) : channelSource)
    );
    UpdateApplyOutcome applied;

    try {
        await using var provider = services.BuildServiceProvider();
        var updater = provider.GetRequiredService<UpdateService>();
        var check = await updater.CheckAsync(cancellationToken: cancel.Token, now: DateTimeOffset.UtcNow);

        if (check.Outcome != UpdateCheckOutcome.Available) {
            applied = new UpdateApplyOutcome(Applied: false, Detail: $"{check.Outcome}: {check.Detail}");
        } else {
            Say(line: $"Installing {check.Manifest!.Version}{((current == "0.0.0") ? string.Empty : $" over {current}")}{((check.Manifest.Notes is { Length: > 0 } notes) ? $" ({notes})" : string.Empty)}.");
            applied = await updater.ApplyAsync(cancellationToken: cancel.Token, now: DateTimeOffset.UtcNow, waitForOtherAppliers: true);
        }
    } catch (OperationCanceledException) {
        // What arrived is kept, so the next run downloads only the rest.
        log.Write(line: "closed before the end");
        return 1;
    }

    var installed = ReleasePolicy.ReadUnlocked(installRoot: root).Current;

    if (!applied.Applied) {
        if (installed is null) { return Refuse(code: 1, line: $"Nothing was installed. {applied.Detail}"); }
        Say(line: $"Nothing new was installed: {applied.Detail}");
    }
    try {
        SetupInstall.LayLauncher(configuration: configuration, installRoot: root, version: installed!);
    } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
        return Refuse(code: 1, line: $"Version {installed} is installed, but its launcher could not be laid beside it: {exception.Message}");
    }
    Say(line: $"{installed} is current in {root}.");
    if (arguments.Start != SetupArguments.DefaultStart) { return 0; }

    var inSteam = false;

    if (arguments.Shortcuts) {
        try {
            foreach (var icon in SetupShortcuts.Make(installRoot: root, name: name, version: installed!)) { Say(line: $"Icon: {icon}"); }
            if (SetupSteam.Offered() is { } command) {
                Say(line: "Adding Puck to your Steam library");
                var missing = SetupSteam.Add(artwork: root, command: command, entry: SetupShortcuts.MenuEntry(installRoot: root), name: name);

                inSteam = (missing is null);
                Say(line: (missing ?? $"{name} is in your Steam library."));
            }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            // The install is whole without its icons, and it still opens below.
            Say(line: $"No icon could be made: {exception.Message}");
        }
    }
    Say(line: $"Start it with its icon, or with \"{SetupInstall.StubOf(installRoot: root)}\"");
    Say(line: $"Something wrong? \"{SetupInstall.InstallerOf(installRoot: root)}\" --report packs the logs into one file to send.");
    if (!window.IsWindow) { return 0; }
    // On a machine that plays through Steam the library is where the person goes next; anywhere else the game opens.
    window.Finish(text: (inSteam
        ? $"{name} is installed and in your Steam library, under Non-Steam. Go back to Gaming Mode and play it there."
        : (arguments.Plays ? null : $"{name} is installed in {root}.")));
    if (!inSteam && arguments.Plays) { Play(); }
    return 0;
}
void Play() {
    try {
        using var game = Process.Start(startInfo: new ProcessStartInfo(fileName: SetupInstall.StubOf(installRoot: root)) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = root });
    } catch (Win32Exception) {
        // The icon the install just made starts it.
    }
}
