using Microsoft.Extensions.DependencyInjection;
using Puck.Confinement;
using Puck.Launcher;
using Puck.Launcher.Release;
using Puck.Launcher.Setup;

// Installs or updates a player build from a release channel into an install root, through the ordinary update chain:
// the channel's signed manifest is verified against the anchor the root pinned, its files are staged by content pin and
// the release record names the new version current. The stub the release carries is then laid beside the record, so the
// stub starts the installed version from then on. The same program takes the install away again and collects its logs.
SetupArguments arguments;

try {
    arguments = SetupArguments.Parse(args: args);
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
var channel = (pinned?.Channel ?? arguments.Channel ?? OfficialRelease.Current.Channel);
var configuration = SetupInstall.Configure(channel: channel, data: arguments.Data, installRoot: root, start: arguments.Start);
// What the icons and the messages call the install.
var name = ((pinned?.Test ?? arguments.Test) ? $"Puck ({channel}, a test)" : (string.Equals(a: channel, b: OfficialRelease.Current.Channel, comparisonType: StringComparison.OrdinalIgnoreCase) ? "Puck" : $"Puck ({channel})"));

try {
    return (arguments.Action switch {
        SetupAction.Report => Report(),
        SetupAction.Uninstall => Uninstall(),
        _ => await InstallAsync(),
    });
} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException) {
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
    Console.Out.WriteLine(value: $"setup: {name} is removed from {root}.");
    if (configuration.SavesDirectory is { } saves) { Console.Out.WriteLine(value: $"setup: your characters, worlds and settings are still in {saves}; a new install of the same channel finds them there. Delete that folder to remove them too."); }
    return 0;
}
async Task<int> InstallAsync() {
    using var log = RunLog.Open(directory: configuration.LogsDirectory, name: "setup");

    void Say(string line) {
        Console.Out.WriteLine(value: $"setup: {line}");
        log.Write(line: line);
    }
    int Refuse(string line, int code) {
        Console.Error.WriteLine(value: $"setup: {line}");
        log.Write(line: line);
        return code;
    }

    ChannelSubscription subscription;

    if (hasSubscription) {
        if (((arguments.Source is { } named) && !string.Equals(a: named.TrimEnd('/'), b: pinned!.Source.TrimEnd('/'), comparisonType: StringComparison.Ordinal)) ||
            ((arguments.Channel is { } other) && !string.Equals(a: other, b: pinned!.Channel, comparisonType: StringComparison.Ordinal))) {
            return Refuse(code: 2, line: $"{root} already follows {pinned!.Source} ({pinned.Channel}); install another channel into another folder.");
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
        options: new UpdateOptions(App: arguments.App, CacheRoot: root, Channel: subscription.Channel, InstalledVersion: current, Progress: new SetupProgress(), TrustAnchor: subscription.TrustAnchor),
        releaseSource: ((arguments.Release is { } release) ? new PinnedReleaseSource(inner: channelSource, length: arguments.ReleaseSize, pin: release) : channelSource)
    );
    UpdateApplyOutcome applied;

    await using (var provider = services.BuildServiceProvider()) {
        var updater = provider.GetRequiredService<UpdateService>();
        var check = await updater.CheckAsync(cancellationToken: CancellationToken.None, now: DateTimeOffset.UtcNow);

        if (check.Outcome != UpdateCheckOutcome.Available) {
            applied = new UpdateApplyOutcome(Applied: false, Detail: $"{check.Outcome}: {check.Detail}");
        } else {
            Say(line: $"installing {check.Manifest!.Version} over {current}{((check.Manifest.Notes is { Length: > 0 } notes) ? $" ({notes})" : string.Empty)}.");
            applied = await updater.ApplyAsync(cancellationToken: CancellationToken.None, now: DateTimeOffset.UtcNow, waitForOtherAppliers: true);
        }
    }

    var installed = ReleasePolicy.ReadUnlocked(installRoot: root).Current;

    if (!applied.Applied) {
        Say(line: $"nothing new was installed: {applied.Detail}");
        if (installed is null) { return 1; }
    }
    try {
        SetupInstall.LayLauncher(configuration: configuration, installRoot: root, version: installed!);
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
        return Refuse(code: 1, line: $"version {installed} is installed, but its launcher could not be laid beside it: {exception.Message}");
    }
    Say(line: $"{installed} is current in {root}.");
    if (arguments.Start != SetupArguments.DefaultStart) { return 0; }
    if (arguments.Shortcuts) {
        try {
            foreach (var icon in SetupShortcuts.Make(installRoot: root, name: name, version: installed!)) { Say(line: $"icon: {icon}"); }
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            // The install is whole without its icons, and the line below starts it.
            _ = Refuse(code: 0, line: $"no icon could be made: {exception.Message}");
        }
        if (arguments.Steam) {
            Say(line: ((SetupSteam.Add(entry: SetupShortcuts.MenuEntry(installRoot: root)) is { } refused)
                ? $"not added to Steam: {refused}"
                : $"Steam was asked to add {name}; it is in the library under Non-Steam."));
        } else if (SetupSteam.IsOffered()) {
            Say(line: $"to play in Gaming Mode, add it to Steam: {SetupSteam.Command} \"{SetupShortcuts.MenuEntry(installRoot: root)}\"");
        }
    }
    Say(line: $"start it with its icon, or with \"{SetupInstall.StubOf(installRoot: root)}\"");
    Say(line: $"something wrong? \"{SetupInstall.InstallerOf(installRoot: root)}\" --report packs the logs into one file to send.");
    return 0;
}
