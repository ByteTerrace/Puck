using System.CommandLine;
using System.Diagnostics;
using System.Globalization;

using Puck.Assets;
using Puck.Cli.Sweep;

namespace Puck.Cli.Look;

/// <summary>
/// <c>puck look &lt;world&gt; --attach &lt;running World&gt;</c>: a look at a place from every side at once. It drives the
/// attached World through the world's fixed cameras (or those <c>--cameras</c> names), waits at each for the bakes to
/// stand at their demanded detail (<c>world.wait residency</c>) and then for the World's own work to settle
/// (<c>world.benchmark settled work</c>: bakes landed, shaders specialized, lighting converged), both within
/// <c>--settle</c>, takes a settled capture naming the World's settled stamp it was taken under, and writes each still, one
/// contact sheet of them all and the same sheet in five grey values, which shows a scene's value masses with its colour
/// and detail taken away. For each still it prints its tile on the sheets, its mean luma, the share of its pixels in each
/// value band and its three strongest hues with their saturation, so a palette is read as numbers as well as by eye.
/// With <c>--reference</c> it also measures each still against the same view rendered with no tolerance
/// (<c>world.tolerance reference</c>, or the script <c>--against</c> names with <c>--restore</c> to undo it): it holds
/// the simulation, takes the still twice and the reference twice, and prints whether the still stands within the
/// tolerance the World runs (<c>world.tolerance</c>), the share of its pixels outside it, how far its edges sit from the
/// reference's in pixels and how far its smooth regions read from it in levels (<see cref="LookError"/>), writing the
/// reference and an error map beside the still. <c>--here</c> looks through the view the World already shows.
/// Each view is read twice, as a settled still and as a frame the display shows, and the second is what a player sees
/// at rest. The view keeps its own exposure throughout, since a pinned exposure adapts nothing locally and so shows
/// another picture; a meter that travels during a reading leaves the two stills disagreeing, and the reading is taken
/// again. A light that moves by itself (a day clock) is held by the operator (<c>world.timeline hold</c>).
/// The World keeps the last camera's view. Exit codes: 0 every camera's still written and, under a reference, every
/// reading within tolerance; 1 a camera yielded no still, or a reading is outside tolerance or reached no verdict; 2 the
/// document could not be read, the World could not be attached, or a usage error.
/// </summary>
public static class LookCommand {
    private const int ValueBands = 5;
    private static readonly string[] HueNames = ["red", "orange", "yellow", "lime", "green", "spring", "cyan", "azure", "blue", "violet", "magenta", "rose"];

    /// <summary>Creates the verb.</summary>
    /// <returns>The <c>look</c> command.</returns>
    public static Command Create() {
        var worldArgument = new Argument<string>(name: "world") { Description = "The world the running World plays: a package folder or a .puck document, read for its cameras." };
        var attachOption = new Option<string>(name: "--attach") { Description = "The running World: a process id, attachment id or attachment file.", Required = true };
        var camerasOption = new Option<string?>(name: "--cameras") { Description = "The cameras to look through, comma-separated (default: every fixed camera the world authors)." };
        var outOption = CliOptions.Output(description: "The directory the stills and sheets are written to (default: look in the working directory).");
        var settleOption = CliOptions.Count(defaultValue: 90, description: "The seconds each camera, and each change of configuration a reference reading makes, may wait for its bakes and then for the World to read settled.", maximum: 600, minimum: 1, name: "--settle");
        var tileOption = CliOptions.Count(defaultValue: 640, description: "The width of one still on the sheets, in pixels.", maximum: 1920, minimum: 64, name: "--tile");
        var hereOption = new Option<bool>(name: "--here") { Description = "Look through the view the World already shows instead of its fixed cameras." };
        var referenceOption = new Option<bool>(name: "--reference") { Description = "Measure each still against its reference: the same view with no tolerance, in pixels of edge place and levels of value." };
        var againstOption = new Option<string?>(name: "--against") { Description = $"The console script that turns the reference on (default: {ReferenceOn}); with --restore, any two configurations are measured against each other." };
        var restoreOption = new Option<string?>(name: "--restore") { Description = $"The console script that turns the reference off again (default: {ReferenceOff})." };
        var command = new Command(name: "look", description: "Capture a running World through every fixed camera, settled, as stills, a contact sheet and a value sheet, and with --reference measure each still against its reference and the World's tolerance.") {
            worldArgument,
            attachOption,
            camerasOption,
            outOption,
            settleOption,
            tileOption,
            hereOption,
            referenceOption,
            againstOption,
            restoreOption,
        };

        command.Detail(detail: """
            Exit codes: 0 every camera's still was written and, under --reference or --against, every
            reading (the settled still and the worst presented frame) is within tolerance; 1 a camera
            yielded no still, or a reading is outside tolerance or never stood still long enough to
            judge; 2 the document could not be read, the World could not be attached, or a usage error.
            """);

        command.SetAction(action: parseResult => Run(
            attach: parseResult.GetValue(option: attachOption)!,
            cameras: parseResult.GetValue(option: camerasOption),
            here: parseResult.GetValue(option: hereOption),
            outPath: (parseResult.GetValue(option: outOption) ?? "look"),
            reference: ((parseResult.GetValue(option: referenceOption) || (parseResult.GetValue(option: againstOption) is not null))
                ? ((parseResult.GetValue(option: againstOption) ?? ReferenceOn), (parseResult.GetValue(option: restoreOption) ?? ReferenceOff))
                : null),
            settle: parseResult.GetValue(option: settleOption),
            tile: parseResult.GetValue(option: tileOption),
            worldPath: parseResult.GetValue(argument: worldArgument)!
        ));

        return command;
    }

    private const string ReferenceOn = "world.tolerance reference on";
    private const string ReferenceOff = "world.tolerance reference off";
    // The view the World already shows, as a camera name no document can author.
    private const string Here = "(here)";

    private static int Run(string worldPath, string attach, string? cameras, bool here, string outPath, (string On, string Off)? reference, int settle, int tile) {
        if (!CliWorldDocuments.TryLoad(definition: out var definition, fullPath: out var fullPath, path: worldPath, reason: out var reason)) {
            return CliExit.Refuse(verb: "look", what: fullPath, why: reason);
        }
        var names = (here
            ? [Here]
            : ((cameras is null)
                ? definition.Cameras.Select(selector: static camera => camera.Name).ToArray()
                : cameras.Split(separator: ',', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))));

        if (names.Length == 0) {
            Console.Error.WriteLine(value: "look: the world authors no camera; name some with --cameras, or pass --here.");
            return 2;
        }
        // A measured still settles once for itself and twice a reading (the reference and the restored view), over at most
        // Attempts readings, each settle followed by a few captures.
        using var budget = new SuiteBudget(total: TimeSpan.FromSeconds(value: ((names.Length * (((reference is null) ? 1 : (1 + (2 * Attempts))) * (settle + 150))) + 60)));

        if (!SweepWorld.TryAttach(budget: budget, error: out var error, session: out var world, world: attach)) {
            return CliExit.Refuse(verb: "look", what: attach, why: error);
        }
        var directory = Directory.CreateDirectory(path: outPath).FullName;
        var stills = new List<(string Name, PngImage Image)>();
        var missed = new List<string>();
        var judged = new List<string>();

        using (world) {
            var tolerance = ((reference is null) ? LookTolerance.Bound : ToleranceOf(world: world!));

            if (reference is not null) { Console.WriteLine(value: $"look: judged against {tolerance}, a still within it when at most {(100.0 * LookError.Bar).ToString(format: "0.##", provider: CultureInfo.InvariantCulture)}% of its pixels lie outside"); }
            foreach (var name in names) {
                var wait = $"world.wait residency {settle.ToString(provider: CultureInfo.InvariantCulture)}";
                var file = ((name == Here) ? "here" : name);
                var clock = Stopwatch.StartNew();
                var framed = world!.Run(script: ((name == Here) ? wait : $"view.override layout {name}\n{wait}"), timeoutSeconds: (settle + 30));

                // A still and its reference show one state: the simulation stands from the first capture to the last.
                if (reference is not null) { _ = world.Run(script: "world.rate pause"); }
                var stamp = Settled(clock: clock, settle: settle, world: world);
                var png = world.Capture(output: out var capture, tick: null);

                if (png is null) {
                    Console.Error.WriteLine(value: $"look: {name}: no still ({Brief(text: capture)}).");
                    missed.Add(item: name);
                    if (reference is not null) { _ = world.Run(script: "world.rate resume"); }
                    continue;
                }
                var image = PngDecoder.Decode(pngBytes: png);

                File.WriteAllBytes(bytes: png, path: Path.Combine(path1: directory, path2: (file + ".png")));
                stills.Add(item: (name, image));
                Console.WriteLine(value: $"look: {name} tile={Tile(index: (stills.Count - 1), count: names.Length)} {Describe(image: image)} {(framed.Ok ? "bakes settled" : "bakes not settled")}, {stamp}; {Brief(text: capture)}");
                if (reference is { } scripts) {
                    var (reading, held) = Measure(world: world, directory: directory, file: file, scripts: scripts, still: image, stillStamp: stamp, tolerance: tolerance, wait: wait, settle: settle);

                    Console.WriteLine(value: $"look: {name} {reading}");
                    if (!held) { judged.Add(item: name); }
                    _ = world.Run(script: "world.rate resume");
                }
            }
        }
        if (stills.Count == 0) {
            Console.Error.WriteLine(value: "look: no still was taken.");
            return CliExit.Failed;
        }
        WriteSheets(directory: directory, slots: names.Length, stills: stills, tile: tile);
        Console.WriteLine(value: $"look: wrote {stills.Count} still(s), sheet.png and values.png to {directory}");
        return Verdict(judged: judged, missed: missed);
    }
    /// <summary>The verdict of a look: a camera that yielded no still, or a reading that is outside its tolerance or no
    /// verdict at all, fails it; every still taken and every reading within passes.</summary>
    /// <param name="missed">The cameras that yielded no still.</param>
    /// <param name="judged">The cameras whose reference reading did not hold.</param>
    /// <returns>0 every still taken and every reading held; 1 otherwise.</returns>
    public static int Verdict(IReadOnlyList<string> missed, IReadOnlyList<string> judged) {
        if (missed.Count > 0) { Console.Error.WriteLine(value: $"look: {missed.Count} camera(s) yielded no still: {string.Join(separator: ", ", values: missed)}."); }
        if (judged.Count > 0) { Console.Error.WriteLine(value: $"look: {judged.Count} reading(s) outside tolerance or without a verdict: {string.Join(separator: ", ", values: judged)}."); }

        return (((missed.Count + judged.Count) == 0) ? CliExit.Success : CliExit.Failed);
    }

    // The share of a still's pixels that may differ between its two takes before the reading is taken again: past it the
    // scene was still settling (lighting converging, a bake landing), and what moved would read as error.
    private const double SettledShare = 0.03;
    // The readings a still gets before its last one is printed whatever it shows.
    private const int Attempts = 4;
    // The milliseconds a view presents on after a still before a frame of it is read as presented: long enough for its
    // histories to fall back from a still's convergence to what they hold in play.
    private const int PresentedLeadMilliseconds = 2000;
    // The frames read as presented for one verdict: one for each frame of a held tile's interval.
    private const int PresentedFrames = 4;

    // The tolerance the World runs, from its own echo: what a still of it is judged against. An echo this cannot read
    // (an older World's) judges against the display's own bound.
    private static LookTolerance ToleranceOf(SweepWorld world) {
        var echo = world.Run(script: "world.tolerance").Output;
        var runs = System.Text.RegularExpressions.Regex.Match(input: echo, pattern: @"runs form=(?<form>[0-9.eE+-]+)px edges=(?<edges>[0-9.eE+-]+)px light=(?<light>[0-9.eE+-]+)px value=(?<value>[0-9.eE+-]+)lv");

        if (!runs.Success) { return LookTolerance.Bound; }
        float Member(string name) => float.Parse(provider: CultureInfo.InvariantCulture, s: runs.Groups[name].Value);

        return new LookTolerance(Edge: (Member(name: "form") + Member(name: "edges")), Smooth: Member(name: "light"), Value: Member(name: "value"));
    }

    // Holds until the World's own work reads settled (its bakes landed, shaders specialized, lighting converged), within
    // what is left of a settle allowance on a clock started before the bakes' wait, and answers the World's whole stamp,
    // which the captures after it are taken under. The rest of the stamp is no wait's to clear: the device's own state
    // (a relight behind its age bound) stands however long the World runs, and the GPU clock changes no picture. A
    // reading taken while the lighting still converges (a relight a configuration change restarted) says so rather than
    // reading as the view's error.
    private static string Settled(SweepWorld world, Stopwatch clock, int settle) {
        var left = (TimeSpan.FromSeconds(seconds: settle) - clock.Elapsed);

        if (left > TimeSpan.Zero) { _ = world.WaitForSettled(query: SweepWorld.SettledWorkQuery, settle: left); }

        return world.Settledness();
    }

    // Measures a still against its reference. The still's second take comes after the reference, so the two stills
    // bracket it: a pixel that drifted anywhere in between disagrees across them and is left out, and a reading whose
    // stills disagree on more than SettledShare of the picture is taken again from the later still. Each change of
    // configuration waits for the bakes and then the World's own work, and the capture after it is taken and thrown
    // away, so the ones kept are of views that converged under it; the reading names the stamp each was taken under.
    // The frame the display shows is read against the same reference, where the stills agree.
    // The reading's text and whether it held: the settled still and the worst presented frame within tolerance, and the
    // picture stood still long enough to be judged.
    private static (string Text, bool Held) Measure(SweepWorld world, string directory, string file, (string On, string Off) scripts, PngImage still, string stillStamp, LookTolerance tolerance, string wait, int settle) {
        var shown = new List<(byte[] Png, PngImage Image)>();

        // A still holds presentation until its views converge, and a player sees no such frame: the picture judged is a
        // frame as the display shows it, taken once the views have run on from the still for a while. A view's frames
        // differ (a held tile's turn, a light term's rotating taps), so several are read and the worst is the verdict.
        Thread.Sleep(millisecondsTimeout: PresentedLeadMilliseconds);
        for (var frame = 0; (frame < PresentedFrames); frame++) {
            if (world.Capture(output: out _, presented: true, tick: null) is { } presented) { shown.Add(item: (presented, PngDecoder.Decode(pngBytes: presented))); }
        }
        var shownStamp = world.Settledness();

        for (var attempt = 1; ; attempt++) {
            var clock = Stopwatch.StartNew();
            var turned = world.Run(script: $"{scripts.On}\n{wait}", timeoutSeconds: (settle + 30));
            byte[]? reference = null, referenceAgain = null;
            var (refusal, referenceStamp) = ("", "");

            if (turned.Ok) {
                referenceStamp = Settled(clock: clock, settle: settle, world: world);
                _ = world.Capture(output: out _, tick: null);
                reference = world.Capture(output: out refusal, tick: null);
                referenceAgain = ((reference is null) ? null : world.Capture(output: out refusal, tick: null));
            } else {
                refusal = string.Join(separator: "; ", values: turned.Refusals);
            }
            clock.Restart();
            var restored = world.Run(script: $"{scripts.Off}\n{wait}", timeoutSeconds: (settle + 30));
            var againStamp = Settled(clock: clock, settle: settle, world: world);

            _ = world.Capture(output: out _, tick: null);
            if ((reference is null) || (referenceAgain is null)) { return ($"error: no reference ({Brief(text: refusal)}).", false); }
            var again = world.Capture(output: out var second, tick: null);

            if (again is null) { return ($"error: no second still ({Brief(text: second)}).", false); }
            var after = PngDecoder.Decode(pngBytes: again);
            var (truth, truthAgain) = (PngDecoder.Decode(pngBytes: reference), PngDecoder.Decode(pngBytes: referenceAgain));
            var error = LookError.Measure(map: out var map, reference: truth, referenceAgain: truthAgain, still: still, stillAgain: after, tolerance: tolerance);

            if ((attempt < Attempts) && (error.Unstable > (SettledShare * error.Pixels))) {
                (still, stillStamp) = (after, againStamp);
                continue;
            }
            var taken = $"\nlook:   taken under: still {stillStamp}, reference {referenceStamp}, second still {againStamp}, presented {shownStamp}";

            File.WriteAllBytes(bytes: reference, path: Path.Combine(path1: directory, path2: (file + ".reference.png")));
            PngEncoder.Write(height: still.Height, path: Path.Combine(path1: directory, path2: (file + ".error.png")), rgba: map, width: still.Width);
            // A picture whose two stills still disagree after the last reading shows something that moves by itself over
            // more of it than the bar allows outside, so what is left to judge is no verdict on the view.
            var unsettled = (error.Unstable > (SettledShare * error.Pixels));
            var notes = $"{((attempt > 1) ? $" (reading {attempt}: the scene was still settling)" : "")}{(unsettled ? " (NO VERDICT: the picture never stood still)" : "")}{(restored.Ok ? "" : " (the restoring script was refused)")}";

            if (shown.Count == 0) { return ($"settled {error.Describe()}{notes}\nlook:   presented: no frame was read{taken}", (error.Within && !unsettled)); }
            var worst = -1;
            LookError? worstError = null;
            byte[]? worstMap = null;

            for (var frame = 0; (frame < shown.Count); frame++) {
                var read = LookError.Measure(judged: shown[frame].Image, map: out var shownMap, reference: truth, referenceAgain: truthAgain, still: still, stillAgain: after, tolerance: tolerance);

                if ((worstError is null) || (read.Outside > worstError.Outside)) { (worst, worstError, worstMap) = (frame, read, shownMap); }
            }
            File.WriteAllBytes(bytes: shown[worst].Png, path: Path.Combine(path1: directory, path2: (file + ".presented.png")));
            PngEncoder.Write(height: still.Height, path: Path.Combine(path1: directory, path2: (file + ".presented.error.png")), rgba: worstMap!, width: still.Width);

            return ($"settled {error.Describe()}{notes}\nlook:   presented {worstError!.Describe()} (the worst of {shown.Count} frames){taken}", (error.Within && worstError.Within && !unsettled));
        }
    }

    // The sheets' columns for a count of stills: two for up to four, three beyond, so a tile stays legible.
    private static int Columns(int count) => ((count <= 4) ? Math.Min(val1: count, val2: 2) : 3);
    private static string Tile(int index, int count) => $"(column {(index % Columns(count: count)) + 1}, row {(index / Columns(count: count)) + 1})";
    private static string Brief(string text) => ((text.Length > 110) ? (text.AsSpan(start: 0, length: 110).ToString() + "…") : text).ReplaceLineEndings(replacementText: " ");

    // The luma a value band and the mean are measured in: Rec. 709 weights over the display-encoded channels, which is
    // near enough to perceived lightness to rank a scene's masses.
    private static float Luma(ReadOnlySpan<byte> pixel) => (((0.2126f * pixel[0]) + (0.7152f * pixel[1]) + (0.0722f * pixel[2])) / 255f);

    private static string Describe(PngImage image) {
        Span<long> bands = stackalloc long[ValueBands];
        Span<long> hues = stackalloc long[HueNames.Length];
        Span<double> saturations = stackalloc double[HueNames.Length];
        var pixels = image.RgbaPixels.AsSpan();
        var total = (long)image.Width * image.Height;
        var sum = 0.0;

        for (var at = 0; (at < pixels.Length); at += 4) {
            var luma = Luma(pixel: pixels.Slice(start: at, length: 3));
            var (r, g, b) = (pixels[at] / 255f, pixels[at + 1] / 255f, pixels[at + 2] / 255f);
            var (max, min) = (MathF.Max(x: r, y: MathF.Max(x: g, y: b)), MathF.Min(x: r, y: MathF.Min(x: g, y: b)));
            var saturation = ((max > 0f) ? ((max - min) / max) : 0f);

            sum += luma;
            bands[Math.Min(val1: (ValueBands - 1), val2: (int)(luma * ValueBands))]++;
            if (saturation < 0.15f) { continue; }
            var hue = ((max == r) ? (((g - b) / (max - min)) % 6f) : ((max == g) ? (((b - r) / (max - min)) + 2f) : (((r - g) / (max - min)) + 4f)));
            var bin = (((int)MathF.Round(x: (((hue < 0f) ? (hue + 6f) : hue) * 2f))) % HueNames.Length);

            hues[bin]++;
            saturations[bin] += saturation;
        }
        var shares = new string[ValueBands];

        for (var band = 0; (band < ValueBands); band++) { shares[band] = ((100.0 * bands[band]) / total).ToString(format: "0", provider: CultureInfo.InvariantCulture); }
        var order = Enumerable.Range(start: 0, count: HueNames.Length).ToArray();
        var counts = hues.ToArray();
        var strengths = saturations.ToArray();

        Array.Sort(keys: counts.Select(selector: static count => -count).ToArray(), items: order);
        var strongest = order.Take(count: 3).Where(predicate: bin => (counts[bin] > 0L))
            .Select(selector: bin => $"{HueNames[bin]} {((100.0 * counts[bin]) / total).ToString(format: "0", provider: CultureInfo.InvariantCulture)}% s={(strengths[bin] / counts[bin]).ToString(format: "0.00", provider: CultureInfo.InvariantCulture)}");

        return $"luma={(sum / total).ToString(format: "0.00", provider: CultureInfo.InvariantCulture)} values dark-to-light=[{string.Join(separator: ' ', value: shares)}]% hues={string.Join(separator: ", ", values: strongest)}";
    }

    // Each still box-filtered to one tile, in the order taken, row-major; the value sheet is the same tiles with each pixel
    // at the centre grey of its value band.
    private static void WriteSheets(string directory, List<(string Name, PngImage Image)> stills, int slots, int tile) {
        var columns = Columns(count: slots);
        var first = stills[0].Image;
        var tileHeight = Math.Max(val1: 1, val2: ((tile * first.Height) / first.Width));
        var rows = (((stills.Count - 1) / columns) + 1);
        var (width, height) = ((columns * tile), (rows * tileHeight));
        var sheet = new byte[(width * height) * 4];
        var values = new byte[sheet.Length];
        Span<byte> mean = stackalloc byte[3];

        for (var index = 0; (index < stills.Count); index++) {
            var image = stills[index].Image;
            var (left, top) = (((index % columns) * tile), ((index / columns) * tileHeight));
            var source = image.RgbaPixels.AsSpan();

            for (var y = 0; (y < tileHeight); y++) {
                var (y0, y1) = (((y * image.Height) / tileHeight), Math.Max(val1: (((y * image.Height) / tileHeight) + 1), val2: (((y + 1) * image.Height) / tileHeight)));

                for (var x = 0; (x < tile); x++) {
                    var (x0, x1) = (((x * image.Width) / tile), Math.Max(val1: (((x * image.Width) / tile) + 1), val2: (((x + 1) * image.Width) / tile)));
                    long r = 0, g = 0, b = 0;

                    for (var sy = y0; (sy < Math.Min(val1: y1, val2: image.Height)); sy++) {
                        for (var sx = x0; (sx < Math.Min(val1: x1, val2: image.Width)); sx++) {
                            var from = (((sy * image.Width) + sx) * 4);

                            r += source[from];
                            g += source[from + 1];
                            b += source[from + 2];
                        }
                    }
                    var count = Math.Max(val1: 1, val2: ((Math.Min(val1: y1, val2: image.Height) - y0) * (Math.Min(val1: x1, val2: image.Width) - x0)));
                    var to = ((((top + y) * width) + (left + x)) * 4);

                    (mean[0], mean[1], mean[2]) = ((byte)(r / count), (byte)(g / count), (byte)(b / count));
                    (sheet[to], sheet[to + 1], sheet[to + 2], sheet[to + 3]) = (mean[0], mean[1], mean[2], 0xFF);
                    var grey = (byte)(((Math.Min(val1: (ValueBands - 1), val2: (int)(Luma(pixel: mean) * ValueBands)) * 2) + 1) * 255 / (2 * ValueBands));

                    (values[to], values[to + 1], values[to + 2], values[to + 3]) = (grey, grey, grey, 0xFF);
                }
            }
        }
        PngEncoder.Write(height: height, path: Path.Combine(path1: directory, path2: "sheet.png"), rgba: sheet, width: width);
        PngEncoder.Write(height: height, path: Path.Combine(path1: directory, path2: "values.png"), rgba: values, width: width);
    }
}
