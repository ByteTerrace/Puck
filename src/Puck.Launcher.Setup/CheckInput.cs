using System.Globalization;
using System.Text.RegularExpressions;

namespace Puck.Launcher.Setup;

/// <summary>Drives the private input world: its controllers, pointers, virtual pad and the wake probe.</summary>
public static class CheckInput {
    internal static async Task ExerciseAsync(CheckPlayer player, CheckReport report, CancellationToken token) {
        await player.AskAsync(prefix: "[world.devices:", script: "world.devices");
        await player.AskAsync(prefix: "[world.players:", script: "player.signal gamepad.leftStick 0 0\nworld.wait 10\nplayer.identity check 1\nworld.wait 10\nworld.players");
        await ProbePointersAsync(ask: player.AskAsync, report: report);

        if (OperatingSystem.IsLinux() && !UinputPad.IsAvailable) {
            report.Block(name: "pad", reason: "No write access to /dev/uinput.");
            report.Block(name: "resume", reason: "No virtual pad for the post-wake probe.");
            return;
        }
        report.Record("pad", false, "No completed movement and turn trial.");
        using var pad = (OperatingSystem.IsLinux() ? UinputPad.CreateCheckPad() : null);
        var transport = ((pad is null) ? "player.signal on Windows, no kernel pad" : "/dev/uinput");

        if (pad is not null) {
            var wait = System.Diagnostics.Stopwatch.StartNew();

            while (true) {
                var devices = await player.AskAsync(prefix: "[world.devices:", script: "world.devices");

                if (devices.Contains(comparisonType: StringComparison.Ordinal, value: $"'{UinputPad.CheckName}'=")) { break; }
                if (wait.Elapsed.TotalSeconds >= 15) { throw new IOException(message: $"Controller did not appear. {devices}"); }
                await Task.Delay(cancellationToken: token, millisecondsDelay: 200);
            }
            pad.Confirm(down: true);
            await player.AskAsync(prefix: "[world.devices:", script: "world.wait 36\nworld.devices");
            pad.Confirm(down: false);
            var seen = await player.AskAsync(prefix: "[world.devices:", script: "world.wait 12\nworld.devices");
            var match = Regex.Match(input: seen, pattern: $@"(gamepad\d+) '{UinputPad.CheckName}'=");

            if (!match.Success) { throw new IOException(message: $"Pad disappeared. {seen}"); }
            var device = match.Groups[1].Value;
            var seated = await player.AskAsync(prefix: "[world.devices:", script: $"player.assign {device} 1\nworld.wait 24\nworld.devices");

            if (!seated.Contains(comparisonType: StringComparison.Ordinal, value: $"{device} '{UinputPad.CheckName}'=p1")) {
                throw new IOException(message: $"The check pad could not take seat one. {seated}");
            }
        }

        await DriveAsync(player, pad, report, transport);
        report.Record("resume", false, "The player did not complete the wake probe.");
        var (slept, reason) = await WakeAlarm.TrySleepAsync(token: token);
        if (slept is null) { report.Block(name: "resume", reason: reason); return; }
        if (slept <= 0) { report.Record("resume", false, reason); return; }
        await DriveAsync(pad: pad, player: player, report: report, sleptSeconds: slept, transport: transport);
    }

    /// <summary>Lays a finger on the view and lifts it, then presses and releases the first mouse button, reading the
    /// contacts and the pointer after each, and records both pointer checks.</summary>
    /// <param name="ask">Sends a script to the player and answers its first line with the prefix.</param>
    /// <param name="report">Receives the touch and mouse results.</param>
    /// <returns>A task that completes when both are recorded.</returns>
    public static async Task ProbePointersAsync(Func<string, string, Task<string>> ask, CheckReport report) {
        ArgumentNullException.ThrowIfNull(argument: ask);
        ArgumentNullException.ThrowIfNull(argument: report);
        await ask("world.view.touch 1 down 37 39", "[world.view.touch:");
        var touch = await ask("world.view.touch", "[world.view.touch:");

        await ask("world.view.touch 1 up 37 39", "[world.view.touch:");
        var up = await ask("world.view.touch", "[world.view.touch:");
        // A signal folds into the next tick, and the pointer answers from the last composed frame: wait 24 ticks of the
        // input world's 240 Hz, several frames at any display rate, before each read.
        var press = await ask("player.signal mouse.button1 press\nworld.wait 24\nworld.view.pointer", "[world.view.pointer:");
        var release = await ask("player.signal mouse.button1 release\nworld.wait 24\nworld.view.pointer", "[world.view.pointer:");

        report.MeasurePointers(down: touch, press: press, release: release, up: up);
    }

    private static async Task DriveAsync(CheckPlayer player, UinputPad? pad, CheckReport report, string transport, double? sleptSeconds = null) {
        async Task<string> ReadAsync(string command, string prefix, int ticks) =>
            await player.AskAsync(prefix: prefix, script: $"world.wait {ticks}\n{command}");

        async Task StickAsync(int forward, int turn) {
            if (pad is null) {
                await player.AskAsync(prefix: "[player.signal: p1 gamepad.rightStick", script: $"player.signal gamepad.leftStick 0 {forward}\nplayer.signal gamepad.rightStick {turn} 0");
            } else {
                pad.Sticks(forward: forward, turn: turn);
            }
        }

        var initial = await ReadAsync(command: "body.where", prefix: "[body.where:", ticks: 48);

        await StickAsync(forward: 1, turn: 0);
        var moved = await ReadAsync(command: "body.where", prefix: "[body.where:", ticks: 120);

        await StickAsync(forward: 0, turn: 0);
        var camera = await ReadAsync(command: "world.view.camera", prefix: "[world.view.camera:", ticks: 72);

        await StickAsync(forward: 0, turn: 1);
        var turned = await ReadAsync(command: "world.view.camera", prefix: "[world.view.camera:", ticks: 100);

        await StickAsync(forward: 0, turn: 0);
        report.MeasureMotion(camera: camera, initial: initial, moved: moved, sleptSeconds: sleptSeconds, transport: transport, turned: turned);
    }

    internal static (double Distance, double Yaw) Delta(string initial, string moved, string camera, string turned) {
        static double Number(Group group) => double.Parse(group.Value, CultureInfo.InvariantCulture);
        static (double X, double Z) Point(string line) {
            var position = Regex.Match(input: line, pattern: @"body:0 pos=\(\s*(-?[\d.]+),\s*-?[\d.]+,\s*(-?[\d.]+)\)");

            return (Number(group: position.Groups[1]), Number(group: position.Groups[2]));
        }
        static double Heading(string line) => Number(group: Regex.Match(input: line, pattern: @" yaw=(-?[\d.]+)").Groups[1]);
        var a = Point(line: initial);
        var b = Point(line: moved);

        return (double.Hypot(x: (b.X - a.X), y: (b.Z - a.Z)), Math.Abs(value: Math.IEEERemainder(x: (Heading(line: turned) - Heading(line: camera)), y: 360)));
    }
}
