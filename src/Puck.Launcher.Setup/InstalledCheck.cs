using Puck.Confinement;

namespace Puck.Launcher.Setup;

internal sealed class InstalledCheck(string output, CancellationToken stop) {
    private readonly CheckReport m_report = new();
    private readonly List<string> m_images = [];

    public static async Task<int> RunAsync(SetupArguments arguments) {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = arguments.Output ?? Path.Combine(home, $"puck-check-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        // Reserve the report before launching. Never replace a file supplied by the caller.
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var cancel = new CancellationTokenSource();
        void Stop(object? sender, ConsoleCancelEventArgs args) {
            args.Cancel = true;
            cancel.Cancel();
        }
        Console.CancelKeyPress += Stop;
        // A Deck's /tmp may be RAM-backed. Keep the player and staged update on the install volume.
        var parent = Directory.GetParent(arguments.InstallRoot);
        var directory = OperatingSystem.IsLinux() && parent is { Exists: true }
            ? Directory.CreateDirectory(Path.Combine(parent.FullName, $"puck-check-{Guid.NewGuid():N}"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)
            : Directory.CreateTempSubdirectory("puck-check-");
        var check = new InstalledCheck(path, cancel.Token);
        try {
            var install = CheckInstallation.Copy(arguments.InstallRoot, directory.FullName);
            check.m_report.Record("install", true, $"Private copy of {install.Version} on {install.Channel.Channel}.");
            await check.ExerciseAsync(install);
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
        var result = check.m_report.Write(file);
        Console.Out.WriteLine($"setup: {path}");
        return result;
    }

    private async Task ExerciseAsync(CheckInstallation install) {
        foreach (var name in new[] { "first", "repeat", "input" }) {
            if (stop.IsCancellationRequested) { return; }
            var start = await StartAsync(install, name, install.Version);
            m_report.Measure(start);
        }
        m_report.Record("captures", m_images.Count == 2, "Presented Gallery images at two moments.", m_images);
        if (stop.IsCancellationRequested) { return; }
        try {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            if (await install.UpdateAsync(m_report, timeout.Token) is { } offered) {
                var run = await StartAsync(install, "updated", offered);
                m_report.Record("update", run.Version == offered && run.DrawnSeconds.HasValue && run.ExitCode == 0 && run.Failure is null,
                    run.Failure ?? "Compared the next running player with the verified offer.", new { from = install.Version, offered, running = run.Version });
            }
        } catch (Exception exception) {
            m_report.Record("update", false, exception.Message);
        }
    }

    private async Task<StartEvidence> StartAsync(CheckInstallation install, string name, string version) {
        Console.Error.WriteLine($"check: {name} ({version})");
        var evidence = new StartEvidence(name);
        m_report.Starts.Add(evidence);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try {
            await using var player = new CheckPlayer(install, version, evidence, timeout.Token);
            await player.ReadyAsync();
            if (evidence.Version != version) { throw new InvalidDataException($"Expected {version}, running {evidence.Version}."); }
            switch (name) {
                case "input": await CheckInput.ExerciseAsync(player, m_report, timeout.Token); break;
                case "repeat": await SampleAsync(player); break;
            }
            await player.FinishAsync();
            if (name == "repeat") {
                foreach (var moment in new[] { "early", "late" }) { Collect(player, moment); }
            }
        } catch (Exception exception) {
            evidence.Failure = exception is OperationCanceledException ? (stop.IsCancellationRequested ? "Interrupted." : "Five-minute launch deadline expired.") : exception.Message;
            m_report.Record(name, false, evidence.Failure);
        }
        return evidence;
    }

    private async Task CaptureAsync(CheckPlayer player, string moment) {
        var name = $"check-{moment}.png";
        await player.AskAsync($"world.screenshot {name} presented\nworld.wait captures 90\nworld.window", "[world.window:");
    }

    // A presented readback can land after the wait releases. Check the files once all writers have exited.
    private void Collect(CheckPlayer player, string moment) {
        var path = Path.Combine(player.Folder, $"check-{moment}.png");
        if (!File.Exists(path)) { return; }
        using var image = File.OpenRead(path);
        var header = new byte[8];
        if (image.Length < 68 || image.Read(header) != 8 || !header.AsSpan().SequenceEqual((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10])) { return; }
        var target = Path.ChangeExtension(output, $"{moment}.png");
        File.Copy(path, target);
        m_images.Add(Path.GetFileName(target));
    }

    private async Task SampleAsync(CheckPlayer player) {
        var evidence = player.Evidence;
        await CaptureAsync(player, "early");
        if (evidence.Summaries.Count < 2) { await player.UntilAsync(_ => evidence.Summaries.Count == 2, "second minute"); }
        var hz = CheckReport.Rate(evidence.Bar);
        if (hz > 0) {
            var command = FormattableString.Invariant($"host.frames 600 {1000d / hz:F6} 600");
            await player.AskAsync($"{command}\nworld.window", "[world.window:");
        }
        await player.AskAsync("world.render-scale\nworld.cadence\nhost.memory\nworld.render-scale\nworld.rates\nworld.window", "[world.window:");
        await CaptureAsync(player, "late");
    }
}
