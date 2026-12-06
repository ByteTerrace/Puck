using System.CommandLine;
using System.Globalization;

using Puck.Assets;
using Puck.Cli.Sweep;

namespace Puck.Cli.Look;

/// <summary>
/// <c>puck look &lt;world&gt; --attach &lt;running World&gt;</c>: a look at a place from every side at once. It drives the
/// attached World through the world's fixed cameras (or those <c>--cameras</c> names), waits at each for the bakes to
/// stand at their demanded detail (<c>world.wait residency</c>), takes a settled capture, and writes each still, one
/// contact sheet of them all and the same sheet in five grey values, which shows a scene's value masses with its colour
/// and detail taken away. For each still it prints its tile on the sheets, its mean luma, the share of its pixels in each
/// value band and its three strongest hues with their saturation, so a palette is read as numbers as well as by eye.
/// The World keeps the last camera's view. Exit codes: 0 written, 1 the World or the document could not be read or no
/// still was taken, 2 a usage error.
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
        var outOption = new Option<string>(name: "--out") { DefaultValueFactory = static _ => "look", Description = "The directory the stills and sheets are written to." };
        var settleOption = new Option<int>(name: "--settle") { DefaultValueFactory = static _ => 90, Description = "The seconds each camera may wait for its bakes, 1 to 600." };
        var tileOption = new Option<int>(name: "--tile") { DefaultValueFactory = static _ => 640, Description = "The width of one still on the sheets, in pixels, 64 to 1920." };
        var command = new Command(name: "look", description: "Capture a running World through every fixed camera, settled, as stills, a contact sheet and a value sheet.") {
            worldArgument,
            attachOption,
            camerasOption,
            outOption,
            settleOption,
            tileOption,
        };

        command.SetAction(action: parseResult => Run(
            attach: parseResult.GetValue(option: attachOption)!,
            cameras: parseResult.GetValue(option: camerasOption),
            outPath: parseResult.GetValue(option: outOption)!,
            settle: parseResult.GetValue(option: settleOption),
            tile: parseResult.GetValue(option: tileOption),
            worldPath: parseResult.GetValue(argument: worldArgument)!
        ));

        return command;
    }

    private static int Run(string worldPath, string attach, string? cameras, string outPath, int settle, int tile) {
        if ((settle < 1) || (settle > 600) || (tile < 64) || (tile > 1920)) {
            Console.Error.WriteLine(value: "look: --settle takes 1 to 600 seconds and --tile 64 to 1920 pixels.");
            return 2;
        }
        if (!CliWorldDocuments.TryLoad(definition: out var definition, fullPath: out var fullPath, path: worldPath, reason: out var reason)) {
            Console.Error.WriteLine(value: $"look: '{fullPath}': {reason}");
            return 1;
        }
        var names = ((cameras is null)
            ? definition.Cameras.Select(selector: static camera => camera.Name).ToArray()
            : cameras.Split(separator: ',', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));

        if (names.Length == 0) {
            Console.Error.WriteLine(value: "look: the world authors no camera; name some with --cameras.");
            return 2;
        }
        using var budget = new SuiteBudget(total: TimeSpan.FromSeconds(value: ((names.Length * (settle + 150)) + 60)));

        if (!SweepWorld.TryAttach(budget: budget, error: out var error, session: out var world, world: attach)) {
            Console.Error.WriteLine(value: $"look: {error}");
            return 1;
        }
        var directory = Directory.CreateDirectory(path: outPath).FullName;
        var stills = new List<(string Name, PngImage Image)>();

        using (world) {
            foreach (var name in names) {
                var framed = world!.Run(script: $"view.override layout {name}\nworld.wait residency {settle.ToString(provider: CultureInfo.InvariantCulture)}", timeoutSeconds: (settle + 30));
                var png = world.Capture(output: out var capture, tick: null);

                if (png is null) {
                    Console.Error.WriteLine(value: $"look: {name}: no still ({Brief(text: capture)}).");
                    continue;
                }
                var image = PngDecoder.Decode(pngBytes: png);

                File.WriteAllBytes(bytes: png, path: Path.Combine(path1: directory, path2: (name + ".png")));
                stills.Add(item: (name, image));
                Console.WriteLine(value: $"look: {name} tile={Tile(index: (stills.Count - 1), count: names.Length)} {Describe(image: image)} {(framed.Ok ? "bakes settled" : "bakes not settled")}; {Brief(text: capture)}");
            }
        }
        if (stills.Count == 0) {
            Console.Error.WriteLine(value: "look: no still was taken.");
            return 1;
        }
        WriteSheets(directory: directory, slots: names.Length, stills: stills, tile: tile);
        Console.WriteLine(value: $"look: wrote {stills.Count} still(s), sheet.png and values.png to {directory}");
        return 0;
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
