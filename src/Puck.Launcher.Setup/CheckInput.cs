using System.Globalization;
using System.Text.RegularExpressions;

namespace Puck.Launcher.Setup;

internal static class CheckInput {
    public static async Task ExerciseAsync(CheckPlayer player, CheckReport report, CancellationToken token) {
        var inventory = await player.AskAsync("world.devices", "[world.devices:");
        var controllers = player.Evidence.Controllers;
        report.Record("controllers", !controllers.Any(line => line.Contains("enumeration failed", StringComparison.Ordinal)),
            inventory, new { connected = Regex.Count(inventory, @"gamepad\d+ '"), decisions = controllers.ToArray() });

        await player.AskAsync("player.signal gamepad.leftStick 0 0\nworld.wait 10\nplayer.identity check 1\nworld.wait 10\nworld.players", "[world.players:");
        var touch = await player.AskAsync("world.view.touch 1 down 37 39\nworld.view.touch", "[world.view.touch: p1 touch");
        var up = await player.AskAsync("world.view.touch 1 up 37 39\nworld.view.touch", "[world.view.touch: no contact");
        report.Record("touch", touch.Contains("touch1 at 37,39", StringComparison.Ordinal), $"{touch} {up}", new { x = 37, y = 39 });
        var press = await player.AskAsync("player.signal mouse.button1 press\nworld.view.pointer", "[world.view.pointer:");
        var release = await player.AskAsync("player.signal mouse.button1 release\nworld.view.pointer", "[world.view.pointer:");
        report.Record("mouse", press.Contains("buttons=L", StringComparison.Ordinal) && !release.Contains("buttons=L", StringComparison.Ordinal),
            $"{press} {release}", new { button = 1 });

        if (OperatingSystem.IsLinux() && !UinputPad.IsAvailable) {
            report.Block("pad", "No write access to /dev/uinput.");
            report.Block("resume", "No virtual pad for the post-wake probe.");
            return;
        }
        using var pad = OperatingSystem.IsLinux() ? UinputPad.CreateCheckPad() : null;
        var transport = pad is null ? "player.signal on Windows, no kernel pad" : "/dev/uinput";
        if (pad is not null) {
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (true) {
                var devices = await player.AskAsync("world.devices", "[world.devices:");
                if (devices.Contains($"'{UinputPad.CheckName}'=", StringComparison.Ordinal)) { break; }
                if (wait.Elapsed.TotalSeconds >= 15) { throw new IOException($"Controller did not appear. {devices}"); }
                await Task.Delay(200, token);
            }
            pad.Send((1, 0x130, 1));
            await player.AskAsync("world.wait 36\nworld.devices", "[world.devices:");
            pad.Send((1, 0x130, 0));
            var seen = await player.AskAsync("world.wait 12\nworld.devices", "[world.devices:");
            var match = Regex.Match(seen, $@"(gamepad\d+) '{UinputPad.CheckName}'=");
            if (!match.Success) { throw new IOException($"Pad disappeared. {seen}"); }
            var device = match.Groups[1].Value;
            var seated = await player.AskAsync($"player.assign {device} 1\nworld.wait 24\nworld.devices", "[world.devices:");
            if (!seated.Contains($"{device} '{UinputPad.CheckName}'=p1", StringComparison.Ordinal)) {
                throw new IOException($"The check pad could not take seat one. {seated}");
            }
        }

        var (distance, yaw) = await DriveAsync(player, pad);
        report.Record("pad", distance > 0.1 && yaw > 2, transport, new { metres = distance, yawDegrees = yaw });
        var (slept, reason) = await WakeAlarm.TrySleepAsync(token);
        if (slept is null) { report.Block("resume", reason); return; }
        if (slept <= 0) { report.Record("resume", false, reason); return; }
        var (after, turned) = await DriveAsync(player, pad);
        report.Record("resume", after > 0.1 && turned > 2, "Same running player after wake.", new { sleptSeconds = slept, metres = after, yawDegrees = turned });
    }

    private static async Task<(double Distance, double Yaw)> DriveAsync(CheckPlayer player, UinputPad? pad) {
        async Task<string> ReadAsync(string command, string prefix, int ticks) =>
            await player.AskAsync($"world.wait {ticks}\n{command}", prefix);

        async Task StickAsync(int forward, int turn) {
            if (pad is null) {
                await player.AskAsync($"player.signal gamepad.leftStick 0 {forward}\nplayer.signal gamepad.rightStick {turn} 0", "[player.signal: p1 gamepad.rightStick");
            } else {
                pad.Sticks(forward, turn);
            }
        }

        var initial = await ReadAsync("body.where", "[body.where:", 48);
        await StickAsync(1, 0);
        var moved = await ReadAsync("body.where", "[body.where:", 120);
        await StickAsync(0, 0);
        var camera = await ReadAsync("world.view.camera", "[world.view.camera:", 72);
        await StickAsync(0, 1);
        var turned = await ReadAsync("world.view.camera", "[world.view.camera:", 100);
        await StickAsync(0, 0);
        return Delta(initial, moved, camera, turned);
    }

    internal static (double Distance, double Yaw) Delta(string initial, string moved, string camera, string turned) {
        static double Number(Group group) => double.Parse(group.Value, CultureInfo.InvariantCulture);
        static (double X, double Z) Point(string line) {
            var position = Regex.Match(line, @"body:0 pos=\(\s*(-?[\d.]+),\s*-?[\d.]+,\s*(-?[\d.]+)\)");
            return (Number(position.Groups[1]), Number(position.Groups[2]));
        }
        static double Heading(string line) => Number(Regex.Match(line, @" yaw=(-?[\d.]+)").Groups[1]);
        var a = Point(initial);
        var b = Point(moved);
        return (double.Hypot(b.X - a.X, b.Z - a.Z), Math.Abs(Math.IEEERemainder(Heading(turned) - Heading(camera), 360)));
    }
}
