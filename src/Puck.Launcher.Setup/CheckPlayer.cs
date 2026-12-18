using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Puck.Launcher.Setup;

// One reader drains each pipe even when the other is busy. Commands wait for a reply from the player,
// never for a delay chosen on another machine.
internal sealed class CheckPlayer : IAsyncDisposable {
    private readonly Channel<string> m_lines = Channel.CreateUnbounded<string>();

    private readonly Process m_child;
    private readonly Stopwatch m_watch;
    private readonly Task m_pipes;
    private readonly CancellationToken m_stop;

    private readonly Queue<string> m_tail = new();

    private double m_launch;
    private bool m_closed;

    public StartEvidence Evidence { get; }
    public string Folder { get; }

    private static int Files(string folder) => (Directory.Exists(path: folder) ? Directory.EnumerateFiles(path: folder, searchPattern: "*", enumerationOptions: new EnumerationOptions {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
        RecurseSubdirectories = true,
    }).Count() : 0);

    public CheckPlayer(CheckInstallation install, string version, StartEvidence evidence, CancellationToken stop) {
        Evidence = evidence;
        Folder = install.Folder(version: version);
        m_stop = stop;
        var mesa = Path.Combine(path1: install.Root, path2: "mesa");

        evidence.MesaFiles = Files(folder: mesa);
        evidence.PipelineFiles = Files(folder: Path.Combine(path1: Folder, path2: "cache", path3: "pipelines"));
        var start = new ProcessStartInfo(fileName: SetupInstall.StubOf(installRoot: install.Root)) {
            ArgumentList = { "--backend", "vulkan" },
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            WorkingDirectory = install.Root,
        };
        // Removing this variable re-enables SDK, PATH and system discovery. An explicit directory is exclusive.
        start.Environment["PUCK_DXC_BIN"] = Directory.CreateDirectory(path: Path.Combine(path1: install.Root, path2: "no-tools")).FullName;
        var temporary = Directory.CreateDirectory(path: Path.Combine(path1: install.Root, path2: "temp")).FullName;

        foreach (var key in new[] { "TMPDIR", "TMP", "TEMP" }) { start.Environment[key] = temporary; }
        start.Environment["MESA_SHADER_CACHE_DIR"] = mesa;
        start.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(path1: install.Root, path2: "bundles");
        if (evidence.Name == "input") {
            var path = Path.Combine(path1: install.Root, path2: "input.world.json");
            using var resource = typeof(CheckPlayer).Assembly.GetManifestResourceStream(name: "input.world.json")!;
            using var file = new FileStream(access: FileAccess.Write, mode: FileMode.CreateNew, path: path);

            resource.CopyTo(destination: file);
            start.ArgumentList.Add(item: "--world");
            start.ArgumentList.Add(item: path);
            start.ArgumentList.Add(item: "--state-dir");
            start.ArgumentList.Add(item: Path.Combine(path1: install.Root, path2: "input-state"));
        } else {
            start.ArgumentList.Add(item: "--devices");
            start.ArgumentList.Add(item: "none");
            if (evidence.Name == "repeat") { start.ArgumentList.Add(item: "--frame-bar"); }
        }
        m_watch = Stopwatch.StartNew();
        m_child = (Process.Start(startInfo: start) ?? throw new IOException(message: "Could not start the stub."));
        m_pipes = DrainAsync();
    }

    private async Task DrainAsync() {
        async Task PumpAsync(StreamReader reader) {
            while (await reader.ReadLineAsync() is { } line) {
                await m_lines.Writer.WriteAsync(line.Trim());
            }
        }
        try {
            await Task.WhenAll(PumpAsync(reader: m_child.StandardOutput), PumpAsync(reader: m_child.StandardError));
        } finally {
            m_lines.Writer.TryComplete();
        }
    }

    public async Task<string> AskAsync(string script, string prefix) {
        await m_child.StandardInput.WriteLineAsync(buffer: script.AsMemory(), cancellationToken: m_stop);
        return await UntilAsync(done: line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: prefix), waitingFor: prefix);
    }
    public async Task<string> UntilAsync(Func<string, bool> done, string waitingFor) {
        await foreach (var line in m_lines.Reader.ReadAllAsync(cancellationToken: m_stop)) {
            Observe(line: line);
            if (done(line)) { return line; }
        }
        throw new IOException(message: $"Player ended before {waitingFor}.");
    }

    private void Observe(string line) {
        if (line.Length == 0) { return; }
        if (m_tail.Count == 10) { m_tail.Dequeue(); }
        m_tail.Enqueue(item: line[..Math.Min(val1: line.Length, val2: 420)]);
        var e = Evidence;

        if (line.Contains(comparisonType: StringComparison.Ordinal, value: "shader compile on")) { e.Compiled = true; }
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[stub: launching version ")) { m_launch = m_watch.Elapsed.TotalSeconds; }
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[run: release ")) { e.Version = line.Split(' ')[2]; }
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[run: graphics ")) { e.Graphics = line; }
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[world.window: size=")) { e.Window = line; }
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[world.device-profile:")) { e.Profile = line; }
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[world.host] window ")) { e.Bar = line; }
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[host.memory: process ")) { e.Memory = line; }
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[host.frames: ")) { e.FrameSummary = line; }
        if (line.StartsWith(value: '#') && (Regex.Match(input: line, pattern: @"^#(\d+) ([\d.]+) ms") is { Success: true } interval)) {
            e.Intervals[long.Parse(s: interval.Groups[1].Value, provider: CultureInfo.InvariantCulture)] = double.Parse(s: interval.Groups[2].Value, provider: CultureInfo.InvariantCulture);
        }
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[gamepad]") || line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[world.devices:")) {
            if ((e.Controllers.Count < 256) && !e.Controllers.Contains(item: line)) { e.Controllers.Add(item: line); }
        }
        if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[host.wait]") || line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[run:") ||
            line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[stub:")) {
            if (e.Stages.Count < 256) { e.Stages.Add(item: line); }
            if (Regex.IsMatch(input: line, pattern: @"^\[run: \d+ frames in ") && (e.Summaries.Count < 2)) { e.Summaries.Add(item: line); }
            double? Seconds(string pattern) => (double.TryParse(s: Regex.Match(input: line, pattern: pattern).Groups[1].Value, provider: CultureInfo.InvariantCulture, result: out var value) ? value : null);
            e.WaitSeconds ??= Seconds(pattern: @"wait screen shown .*?, ([\d.]+) s after the window");
            e.FirstFrameSeconds ??= (m_launch + Seconds(pattern: @"^\[run: first frame ([\d.]+) s"));
            e.DrawnSeconds ??= (m_launch + Seconds(pattern: @"^\[run: world drawn ([\d.]+) s"));
        }
        if ((e.Settings.Count < 128) && Regex.IsMatch(input: line, pattern: @"^(\[world\.(window|target|rates|render-scale|device-profile|shaders.status|cadence|view.camera|players|iteration)|Display pacing:|\[engine:)")) {
            e.Settings.Add(item: line[..Math.Min(val1: line.Length, val2: 1600)]);
        }
    }

    public async Task ReadyAsync() {
        var e = Evidence;

        await m_child.StandardInput.WriteLineAsync(buffer: "world.wait ready\nworld.wait 2\nworld.view.camera".AsMemory(), cancellationToken: m_stop);
        var tick = false;
        var released = false;

        await UntilAsync(done: line => {
            if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[engine: ready at tick ") && line.Contains(comparisonType: StringComparison.Ordinal, value: "world.wait released")) { released = true; }
            if (Regex.IsMatch(input: line, pattern: @"^\[world.view.camera: tick=[1-9]")) {
                tick = true;
                e.ResponsiveSeconds = m_watch.Elapsed.TotalSeconds;
            }
            return (tick && released && e.DrawnSeconds.HasValue && e.FirstFrameSeconds.HasValue);
        }, waitingFor: "a responsive drawn world");
        await AskAsync(prefix: "[world.window:", script: "world.device-profile\nworld.players\nworld.target\nworld.rates\nworld.render-scale\nworld.window");
    }
    public async Task FinishAsync() {
        if (Evidence.Summaries.Count < 2) { await UntilAsync(done: _ => (Evidence.Summaries.Count == 2), waitingFor: "two minute summaries"); }
        await m_child.StandardInput.WriteLineAsync(buffer: "quit".AsMemory(), cancellationToken: m_stop);
        await m_child.WaitForExitAsync(cancellationToken: m_stop);
        await m_pipes.WaitAsync(cancellationToken: m_stop);
        while (m_lines.Reader.TryRead(item: out var line)) { Observe(line: line); }
        Evidence.ExitCode = m_child.ExitCode;
        m_closed = true;
        if (Evidence.ExitCode != 0) { throw new IOException(message: $"Player exited {Evidence.ExitCode}."); }
    }
    public async ValueTask DisposeAsync() {
        using var child = m_child;

        if (!m_closed && !child.HasExited) { child.Kill(entireProcessTree: true); }
        await child.WaitForExitAsync().WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 15));
        Evidence.ExitCode = child.ExitCode;
        await m_pipes.WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 15));
        while (m_lines.Reader.TryRead(item: out var line)) { Observe(line: line); }
        if (!m_closed || (child.ExitCode != 0)) { Evidence.Errors.AddRange(collection: m_tail); }
    }
}
