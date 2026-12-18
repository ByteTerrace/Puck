using Puck.Confinement;

namespace Puck.Launcher.Setup;

internal sealed class InstalledCheck(string output, CancellationToken stop) {
    private readonly string m_capturePrefix = $"check-{Guid.NewGuid():N}";
    private readonly CheckReport m_report = new();
    private readonly List<string> m_images = [];

    public static async Task<int> RunAsync(SetupArguments arguments) {
        var home = Environment.GetFolderPath(folder: Environment.SpecialFolder.UserProfile);
        var path = (arguments.Output ?? Path.Combine(path1: home, path2: $"puck-check-{DateTime.Now:yyyyMMdd-HHmmss}.json"));
        // Reserve the report before launching. Never replace a file supplied by the caller.
        Directory.CreateDirectory(path: Path.GetDirectoryName(path: path)!);
        await using var file = new FileStream(access: FileAccess.Write, mode: FileMode.CreateNew, path: path, share: FileShare.Read);
        using var cancel = new CancellationTokenSource();

        void Stop(object? sender, ConsoleCancelEventArgs args) {
            args.Cancel = true;
            cancel.Cancel();
        }
        Console.CancelKeyPress += Stop;
        // A Deck's /tmp may be RAM-backed. Keep the player and staged update on the install volume.
        var parent = Directory.GetParent(path: arguments.InstallRoot);
        var directory = ((OperatingSystem.IsLinux() && (parent is { Exists: true }))
            ? Directory.CreateDirectory(path: Path.Combine(path1: parent.FullName, path2: $"puck-check-{Guid.NewGuid():N}"), unixCreateMode: UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)
            : Directory.CreateTempSubdirectory(prefix: "puck-check-"));
        var check = new InstalledCheck(output: path, stop: cancel.Token);

        try {
            var install = CheckInstallation.Copy(source: arguments.InstallRoot, scratch: directory.FullName);

            check.m_report.Record(name: "install", passed: true, detail: $"Private copy of {install.Version} on {install.Channel.Channel}: the files its install record pins. Files the release did not ship are left out.",
                numbers: new { leftOut = install.LeftOut });
            await check.ExerciseAsync(install: install);
        } catch (Exception exception) {
            check.m_report.Record("install", false, exception.Message);
        } finally {
            Console.CancelKeyPress -= Stop;
            try {
                ConfinedDirectory.RemoveTree(directory.FullName, removeLinks: true);
                check.m_report.Record("cleanup", true, "Private install, saves and caches removed.");
            } catch (Exception exception) {
                check.m_report.Record("cleanup", false, $"{directory.FullName} remains. {exception.Message}");
            }
        }
        var result = check.m_report.Write(output: file);

        Console.Out.WriteLine(value: $"setup: {path}");
        return result;
    }

    private async Task ExerciseAsync(CheckInstallation install) {
        foreach (var name in new[] { "first", "repeat", "input" }) {
            if (stop.IsCancellationRequested) { return; }
            var start = await StartAsync(install: install, name: name, version: install.Version);

            m_report.Measure(evidence: start);
        }
        m_report.Record(name: "captures", passed: (m_images.Count == 2), detail: "Presented Gallery images at two moments.", numbers: m_images);
        if (stop.IsCancellationRequested) { return; }
        try {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token: stop);

            timeout.CancelAfter(delay: TimeSpan.FromMinutes(minutes: 15));
            if (await install.UpdateAsync(report: m_report, token: timeout.Token) is { } offered) {
                var run = await StartAsync(install: install, name: "updated", version: offered);

                m_report.Record(name: "update", passed: ((run.Version == offered) && run.DrawnSeconds.HasValue && (run.ExitCode == 0) && (run.Failure is null)),
                    detail: (run.Failure ?? "Compared the next running player with the verified offer."), numbers: new { from = install.Version, offered, running = run.Version });
            }
        } catch (Exception exception) {
            m_report.Record("update", false, exception.Message);
        }
    }
    private async Task<StartEvidence> StartAsync(CheckInstallation install, string name, string version) {
        Console.Error.WriteLine(value: $"check: {name} ({version})");
        var evidence = new StartEvidence(name: name);

        m_report.Starts.Add(item: evidence);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token: stop);

        timeout.CancelAfter(delay: TimeSpan.FromMinutes(minutes: 5));
        try {
            await using var player = new CheckPlayer(install: install, version: version, evidence: evidence, stop: timeout.Token);

            await player.ReadyAsync();
            if (evidence.Version != version) { throw new InvalidDataException(message: $"Expected {version}, running {evidence.Version}."); }
            switch (name) {
                case "input": await CheckInput.ExerciseAsync(player: player, report: m_report, token: timeout.Token); break;
                case "repeat": await SampleAsync(player: player); break;
            }
            await player.FinishAsync();
            if (name == "repeat") {
                foreach (var moment in new[] { "early", "late" }) { Collect(moment: moment, player: player); }
            }
        } catch (Exception exception) {
            evidence.Failure = ((exception is OperationCanceledException) ? (stop.IsCancellationRequested ? "Interrupted." : "Five-minute launch deadline expired.") : exception.Message);
            m_report.Record(name, false, evidence.Failure);
        }
        return evidence;
    }
    private async Task CaptureAsync(CheckPlayer player, string moment) {
        var name = $"{m_capturePrefix}-{moment}.png";

        await player.AskAsync(prefix: "[world.window:", script: $"world.screenshot {name} presented\nworld.wait captures 90\nworld.window");
    }
    // A presented readback can land after the wait releases. Check the files once all writers have exited.
    private void Collect(CheckPlayer player, string moment) {
        var path = Path.Combine(path1: player.Folder, path2: $"{m_capturePrefix}-{moment}.png");

        if (!File.Exists(path: path)) { return; }
        using var image = File.OpenRead(path: path);
        var header = new byte[8];

        if ((image.Length < 68) || (image.Read(buffer: header) != 8) || !header.AsSpan().SequenceEqual(other: ((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]))) { return; }
        image.Position = (image.Length - 8);
        if ((image.Read(buffer: header) != 8) || !header.AsSpan().SequenceEqual(other: ((ReadOnlySpan<byte>)[73, 69, 78, 68, 174, 66, 96, 130]))) { return; }
        var target = Path.ChangeExtension(extension: $"{moment}.png", path: output);

        File.Copy(destFileName: target, sourceFileName: path);
        m_images.Add(item: Path.GetFileName(path: target));
    }
    private async Task SampleAsync(CheckPlayer player) {
        var evidence = player.Evidence;

        await CaptureAsync(moment: "early", player: player);
        if (evidence.Summaries.Count < 2) { await player.UntilAsync(done: _ => (evidence.Summaries.Count == 2), waitingFor: "second minute"); }
        var hz = CheckReport.Rate(bar: evidence.Bar);

        if (hz > 0) {
            var command = FormattableString.Invariant(formattable: $"host.frames 600 {(1000d / hz):F6} 600");

            await player.AskAsync(prefix: "[world.window:", script: $"{command}\nworld.window");
        }
        await player.AskAsync(prefix: "[world.window:", script: "world.render-scale\nworld.cadence\nhost.memory\nworld.render-scale\nworld.rates\nworld.window");
        await CaptureAsync(moment: "late", player: player);
    }
}
