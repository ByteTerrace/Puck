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

    private static int Files(string folder) => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", new EnumerationOptions {
        AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = true, IgnoreInaccessible = false
    }).Count() : 0;

    public CheckPlayer(CheckInstallation install, string version, StartEvidence evidence, CancellationToken stop) {
        Evidence = evidence;
        Folder = install.Folder(version);
        m_stop = stop;
        var mesa = Path.Combine(install.Root, "mesa");
        evidence.MesaFiles = Files(mesa);
        evidence.PipelineFiles = Files(Path.Combine(Folder, "cache", "pipelines"));
        var start = new ProcessStartInfo(SetupInstall.StubOf(install.Root)) {
            UseShellExecute = false, WorkingDirectory = install.Root, RedirectStandardError = true, RedirectStandardOutput = true,
            RedirectStandardInput = true, CreateNoWindow = true, ArgumentList = { "--backend", "vulkan" }
        };
        // Removing this variable re-enables SDK, PATH and system discovery. An explicit directory is exclusive.
        start.Environment["PUCK_DXC_BIN"] = Directory.CreateDirectory(Path.Combine(install.Root, "no-tools")).FullName;
        var temporary = Directory.CreateDirectory(Path.Combine(install.Root, "temp")).FullName;
        foreach (var key in new[] { "TMPDIR", "TMP", "TEMP" }) { start.Environment[key] = temporary; }
        start.Environment["MESA_SHADER_CACHE_DIR"] = mesa;
        start.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(install.Root, "bundles");
        if (evidence.Name == "input") {
            var path = Path.Combine(install.Root, "input.world.json");
            using var resource = typeof(CheckPlayer).Assembly.GetManifestResourceStream("input.world.json")!;
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            resource.CopyTo(file);
            start.ArgumentList.Add("--world");
            start.ArgumentList.Add(path);
            start.ArgumentList.Add("--state-dir");
            start.ArgumentList.Add(Path.Combine(install.Root, "input-state"));
        } else {
            start.ArgumentList.Add("--devices");
            start.ArgumentList.Add("none");
            if (evidence.Name == "repeat") { start.ArgumentList.Add("--frame-bar"); }
        }
        m_watch = Stopwatch.StartNew();
        m_child = Process.Start(start) ?? throw new IOException("Could not start the stub.");
        m_pipes = DrainAsync();
    }

    private async Task DrainAsync() {
        async Task PumpAsync(StreamReader reader) {
            while (await reader.ReadLineAsync() is { } line) {
                await m_lines.Writer.WriteAsync(line.Trim());
            }
        }
        try {
            await Task.WhenAll(PumpAsync(m_child.StandardOutput), PumpAsync(m_child.StandardError));
        } finally {
            m_lines.Writer.TryComplete();
        }
    }

    public async Task<string> AskAsync(string script, string prefix) {
        await m_child.StandardInput.WriteLineAsync(script.AsMemory(), m_stop);
        return await UntilAsync(line => line.StartsWith(prefix, StringComparison.Ordinal), prefix);
    }

    public async Task<string> UntilAsync(Func<string, bool> done, string waitingFor) {
        await foreach (var line in m_lines.Reader.ReadAllAsync(m_stop)) {
            Observe(line);
            if (done(line)) { return line; }
        }
        throw new IOException($"Player ended before {waitingFor}.");
    }

    private void Observe(string line) {
        if (line.Length == 0) { return; }
        if (m_tail.Count == 10) { m_tail.Dequeue(); }
        m_tail.Enqueue(line[..Math.Min(line.Length, 420)]);
        var e = Evidence;
        if (line.Contains("shader compile on", StringComparison.Ordinal)) { e.Compiled = true; }
        if (line.StartsWith("[stub: launching version ", StringComparison.Ordinal)) { m_launch = m_watch.Elapsed.TotalSeconds; }
        if (line.StartsWith("[run: release ", StringComparison.Ordinal)) { e.Version = line.Split(' ')[2]; }
        if (line.StartsWith("[run: graphics ", StringComparison.Ordinal)) { e.Graphics = line; }
        if (line.StartsWith("[world.window: size=", StringComparison.Ordinal)) { e.Window = line; }
        if (line.StartsWith("[world.device-profile:", StringComparison.Ordinal)) { e.Profile = line; }
        if (line.StartsWith("[world.host] window ", StringComparison.Ordinal)) { e.Bar = line; }
        if (line.StartsWith("[host.memory: process ", StringComparison.Ordinal)) { e.Memory = line; }
        if (line.StartsWith("[host.frames: ", StringComparison.Ordinal)) { e.FrameSummary = line; }
        if (line.StartsWith('#') && Regex.Match(line, @"^#(\d+) ([\d.]+) ms") is { Success: true } interval) {
            e.Intervals[long.Parse(interval.Groups[1].Value, CultureInfo.InvariantCulture)] = double.Parse(interval.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        if (line.StartsWith("[gamepad]", StringComparison.Ordinal) || line.StartsWith("[world.devices:", StringComparison.Ordinal)) {
            if (e.Controllers.Count < 256 && !e.Controllers.Contains(line)) { e.Controllers.Add(line); }
        }
        if (line.StartsWith("[host.wait]", StringComparison.Ordinal) || line.StartsWith("[run:", StringComparison.Ordinal) ||
            line.StartsWith("[stub:", StringComparison.Ordinal)) {
            if (e.Stages.Count < 256) { e.Stages.Add(line); }
            if (Regex.IsMatch(line, @"^\[run: \d+ frames in ") && e.Summaries.Count < 2) { e.Summaries.Add(line); }
            double? Seconds(string pattern) => double.TryParse(Regex.Match(line, pattern).Groups[1].Value, CultureInfo.InvariantCulture, out var value) ? value : null;
            e.WaitSeconds ??= Seconds(@"wait screen shown .*?, ([\d.]+) s after the window");
            e.FirstFrameSeconds ??= m_launch + Seconds(@"^\[run: first frame ([\d.]+) s");
            e.DrawnSeconds ??= m_launch + Seconds(@"^\[run: world drawn ([\d.]+) s");
        }
        if (e.Settings.Count < 128 && Regex.IsMatch(line, @"^(\[world\.(window|target|rates|render-scale|device-profile|shaders.status|cadence|view.camera|players|iteration)|Display pacing:|\[engine:)")) {
            e.Settings.Add(line[..Math.Min(line.Length, 1600)]);
        }
    }

    public async Task ReadyAsync() {
        var e = Evidence;
        await m_child.StandardInput.WriteLineAsync("world.wait ready\nworld.wait 2\nworld.view.camera".AsMemory(), m_stop);
        var tick = false;
        var released = false;
        await UntilAsync(line => {
            if (line.StartsWith("[engine: ready at tick ", StringComparison.Ordinal) && line.Contains("world.wait released", StringComparison.Ordinal)) { released = true; }
            if (Regex.IsMatch(line, @"^\[world.view.camera: tick=[1-9]")) {
                tick = true;
                e.ResponsiveSeconds = m_watch.Elapsed.TotalSeconds;
            }
            return tick && released && e.DrawnSeconds.HasValue && e.FirstFrameSeconds.HasValue;
        }, "a responsive drawn world");
        await AskAsync("world.device-profile\nworld.players\nworld.target\nworld.rates\nworld.render-scale\nworld.window", "[world.window:");
    }

    public async Task FinishAsync() {
        if (Evidence.Summaries.Count < 2) { await UntilAsync(_ => Evidence.Summaries.Count == 2, "two minute summaries"); }
        await m_child.StandardInput.WriteLineAsync("quit".AsMemory(), m_stop);
        await m_child.WaitForExitAsync(m_stop);
        await m_pipes.WaitAsync(m_stop);
        while (m_lines.Reader.TryRead(out var line)) { Observe(line); }
        Evidence.ExitCode = m_child.ExitCode;
        m_closed = true;
        if (Evidence.ExitCode != 0) { throw new IOException($"Player exited {Evidence.ExitCode}."); }
    }

    public async ValueTask DisposeAsync() {
        using var child = m_child;
        if (!m_closed && !child.HasExited) { child.Kill(entireProcessTree: true); }
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Evidence.ExitCode = child.ExitCode;
        await m_pipes.WaitAsync(TimeSpan.FromSeconds(15));
        while (m_lines.Reader.TryRead(out var line)) { Observe(line); }
        if (!m_closed || child.ExitCode != 0) { Evidence.Errors.AddRange(m_tail); }
    }
}
