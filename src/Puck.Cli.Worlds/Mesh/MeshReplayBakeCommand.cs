using System.CommandLine;
using System.Globalization;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.Vulkan.Presentation;

namespace Puck.Cli.Mesh;

/// <summary>
/// <c>puck mesh replay-bake</c> runs the mesh bake kernels on a dispatch a World captured
/// (<c>world.shaders.bake-capture</c>, <see cref="SdfMeshBakeCapture"/>) on a headless Vulkan device, and compares every
/// sample of each lattice the CPU answered with the CPU's answer (<see cref="SdfMeshBakeReplay"/>), so a kernel binary
/// can be judged against the oracle under any driver, driver setting or compiler. It also counts the samples that differ
/// bit for bit from the ones the World's device wrote, which tells a replay that reproduces the World from one that does
/// not. The driver is whatever the Vulkan loader picks, which the loader's and driver's own environment
/// (<c>VK_ICD_FILENAMES</c>, <c>RADV_DEBUG</c>, <c>ACO_DEBUG</c>) chooses and configures. Exit codes: 0 every sample matched; 1 a sample mismatched; 2 a usage
/// error, an unreadable capture or kernel, or no device.
/// </summary>
public static class MeshReplayBakeCommand {
    private const string Verb = "mesh replay-bake";

    /// <summary>Creates the <c>replay-bake</c> subverb.</summary>
    /// <returns>The subverb.</returns>
    public static Command Create() {
        var captureArgument = new Argument<string>(name: "capture") { Description = "The capture file world.shaders.bake-capture wrote." };
        var kernelOption = new Option<string?>(name: "--kernel") { Description = "SPIR-V for the captured gradient, crossings or contour kernel. Defaults to the matching deployed kernel." };
        var surfaceOption = new Option<string?>(name: "--surface-kernel") { Description = "The surface kernel's SPIR-V, which searches a surface lattice's edges; absent reads this build's deployed sdf-mesh-bake-surface.comp.spv." };
        var repeatOption = CliOptions.Count(defaultValue: 1, description: "Runs the dispatch this many times, reporting each, to tell a steady miscompile from a race.", minimum: 1, name: "--repeat");
        var distanceOption = CliOptions.Amount(description: "Maximum position error in metres. Defaults to 0.001 for field samples and 0.0001 for contour vertices. Crossing masks always match exactly.", minimum: 0, name: "--distance-tolerance");
        var gradientOption = CliOptions.Amount(defaultValue: 0.05, description: "The largest distance between the device's and the CPU's unit gradient directions that matches where the CPU's gradient is exact; one whose CPU gradient took the four taps matches within the larger of this and the taps' own resolution bound.", minimum: 0, name: "--gradient-tolerance");
        var validationOption = new Option<bool>(name: "--validation") { Description = "Runs the device under the Khronos validation layer, its messages on standard error." };
        var latticesOption = new Option<bool>(name: "--lattices") { Description = "Also prints each compared lattice's mismatches." };
        var samplesOption = new Option<string?>(name: "--samples-out") { Description = "Writes the last replay's samples to this file, raw, in the capture's layout, for comparing two runs of a module that no longer computes the captured field (a reduced one)." };
        var poisonOption = new Option<string?>(name: "--poison") { Description = "Follows every buffer the kernel reads with a megabyte of this 32-bit word (hex, such as 7fc00000), past its bound range, and also runs each repeat unpoisoned: a sample that differs between the two read past a binding's end." };
        var command = new Command(
            description: "Replays a captured field, crossing or contour dispatch on headless Vulkan and compares it with the CPU oracle and the World device. Returns 0 on a match, 1 on a mismatch and 2 on error.",
            name: "replay-bake"
        ) { captureArgument, kernelOption, surfaceOption, repeatOption, distanceOption, gradientOption, validationOption, latticesOption, poisonOption, samplesOption };

        command.SetAction(action: parseResult => Run(
            capturePath: parseResult.GetValue(argument: captureArgument)!,
            distanceTolerance: parseResult.GetValue(option: distanceOption),
            gradientTolerance: (float)parseResult.GetValue(option: gradientOption)!.Value,
            kernelPath: parseResult.GetValue(option: kernelOption),
            lattices: parseResult.GetValue(option: latticesOption),
            poison: parseResult.GetValue(option: poisonOption),
            samplesOut: parseResult.GetValue(option: samplesOption),
            surfacePath: parseResult.GetValue(option: surfaceOption),
            repeat: parseResult.GetValue(option: repeatOption),
            validation: parseResult.GetValue(option: validationOption)
        ));

        return command;
    }

    private static int Run(string capturePath, string? kernelPath, string? surfacePath, int repeat, double? distanceTolerance, float gradientTolerance, bool validation, bool lattices, string? poison, string? samplesOut) {
        if (repeat < 1) {
            Console.Error.WriteLine(value: $"{Verb}: --repeat is at least 1.");
            return 2;
        }

        uint? poisonWord = null;

        if (poison is not null) {
            if (!uint.TryParse(s: poison, style: NumberStyles.HexNumber, provider: CultureInfo.InvariantCulture, result: out var parsed)) {
                Console.Error.WriteLine(value: $"{Verb}: --poison is a hex 32-bit word, such as 7fc00000.");
                return 2;
            }
            poisonWord = parsed;
        }

        static string Deployed(SdfKernel kernel) => ShaderTarget.Spirv.DeployedPath(directory: SdfKernelSet.DefaultDirectory, stage: "comp", stem: SdfKernelSet.StemOf(kernel: kernel));
        string kernel;
        string? surfaceKernel;
        SdfMeshBakeCapture capture;
        byte[] bytecode;
        byte[]? surface;

        try {
            capture = SdfMeshBakeCapture.Read(capturePath);
            var replay = capture.Kernel;
            if (replay != SdfKernel.MeshBakeGradient && surfacePath is not null) {
                throw new InvalidDataException("--surface-kernel applies only to a field capture.");
            }
            kernel = Path.GetFullPath(kernelPath ?? Deployed(replay));
            surfaceKernel = replay == SdfKernel.MeshBakeGradient ? Path.GetFullPath(surfacePath ?? Deployed(SdfKernel.MeshBakeSurface)) : null;
            bytecode = File.ReadAllBytes(kernel);
            surface = surfaceKernel is null ? null : File.ReadAllBytes(surfaceKernel);
        } catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException) {
            Console.Error.WriteLine(value: $"{Verb}: {exception.Message}");
            return 2;
        }

        VulkanHeadlessDevice device;

        try {
            device = HeadlessVulkan.Create(applicationName: "puck mesh replay-bake", nameObjects: validation, validation: validation);
        } catch (GpuDeviceUnavailableException exception) {
            Console.Error.WriteLine(value: $"{Verb}: no Vulkan device: {exception.Message}");
            return 2;
        }

        using (device) {
            var note = (capture.Sections.TryGetValue(key: SdfMeshBakeCapture.Note, value: out var noted) ? System.Text.Encoding.UTF8.GetString(bytes: noted) : "none");
            var worldSamples = capture[SdfMeshBakeCapture.DeviceSamples];
            var mismatched = false;

            Console.Out.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler:
                $"{Verb}: device={device.Name} driver={device.Identity?.ToString() ?? "-"} kernel={kernel} surface-kernel={surfaceKernel ?? "-"} capture={Path.GetFullPath(path: capturePath)} ({note})"));
            Console.Out.WriteLine(value: Describe(label: "world-device", comparison: SdfMeshBakeReplay.Compare(capture: capture, distanceTolerance: distanceTolerance, gradientTolerance: gradientTolerance, samples: worldSamples), differing: 0, lattices: false));
            for (var run = 0; (run < repeat); run++) {
                var samples = SdfMeshBakeReplay.Run(bytecode: bytecode, capture: capture, services: device.Services, surface: surface);
                var comparison = SdfMeshBakeReplay.Compare(capture: capture, distanceTolerance: distanceTolerance, gradientTolerance: gradientTolerance, samples: samples);

                mismatched |= (comparison.Mismatched != 0);
                if (samplesOut is not null) { File.WriteAllBytes(bytes: samples, path: samplesOut); }
                Console.Out.WriteLine(value: Describe(label: $"replay {run + 1}", comparison: comparison, differing: Differing(capture: capture, left: samples, right: worldSamples), lattices: lattices));
                if (poisonWord is { } word) {
                    var poisoned = SdfMeshBakeReplay.Run(bytecode: bytecode, capture: capture, poison: word, services: device.Services, surface: surface);
                    var poisonedComparison = SdfMeshBakeReplay.Compare(capture: capture, distanceTolerance: distanceTolerance, gradientTolerance: gradientTolerance, samples: poisoned);

                    mismatched |= (poisonedComparison.Mismatched != 0);
                    Console.Out.WriteLine(value: Describe(label: $"poisoned {run + 1}", comparison: poisonedComparison, differing: Differing(capture: capture, left: poisoned, right: worldSamples), lattices: lattices)
                        + string.Create(provider: CultureInfo.InvariantCulture, handler: $" words-differing-from-unpoisoned={Differing(capture: capture, left: poisoned, right: samples)}"));
                }
            }

            return (mismatched ? 1 : 0);
        }
    }

    // The words of the compared lattices that differ bit for bit between two runs' samples.
    private static long Differing(SdfMeshBakeCapture capture, byte[] left, byte[] right) {
        var differing = 0L;
        if (capture.Sections.ContainsKey(SdfMeshBakeCapture.Geometry)) {
            var input = MemoryMarshal.Cast<byte, uint>(left.AsSpan());
            var output = MemoryMarshal.Cast<byte, uint>(right.AsSpan());
            for (var word = 0; word < input.Length; word++) {
                if (input[word] != output[word]) { differing++; }
            }
            return differing;
        }
        var rows = capture[SdfMeshBakeCapture.Lattices];

        for (var row = 0; ((row + 20) <= rows.Length); row += 20) {
            var offset = BitConverter.ToInt32(value: rows, startIndex: row);
            var count = BitConverter.ToInt32(value: rows, startIndex: (row + 4));
            var mode = BitConverter.ToInt32(value: rows, startIndex: (row + 8));

            if (mode != 3) { continue; }

            var a = MemoryMarshal.Cast<byte, uint>(span: left.AsSpan(start: offset, length: (count * 16)));
            var b = MemoryMarshal.Cast<byte, uint>(span: right.AsSpan(start: offset, length: (count * 16)));

            for (var word = 0; (word < a.Length); word++) {
                if (a[word] != b[word]) { differing++; }
            }
        }

        return differing;
    }
    private static string Describe(string label, SdfMeshBakeReplayComparison comparison, long differing, bool lattices) {
        var line = comparison.Geometry is { } geometry
            ? string.Create(CultureInfo.InvariantCulture,
                $"  {label}: kernel={geometry} compared={comparison.Compared} mismatched={comparison.Mismatched} invalid={comparison.ErrorSamples} worst-distance={comparison.WorstDistance:G6} words-differing-from-world={differing}")
            : string.Create(provider: CultureInfo.InvariantCulture, handler:
            $"  {label}: compared={comparison.Compared} cpu-tapped={comparison.Tapped} mismatched={comparison.Mismatched} distance-misses={comparison.DistanceMisses} gradient-misses={comparison.GradientMisses} (on cpu-tapped {comparison.TappedGradientMisses}) non-finite={comparison.NonFinite} error-samples={comparison.ErrorSamples} worst-distance={comparison.WorstDistance:G6} worst-gradient={comparison.WorstGradient:G6} worst-exact-gradient={comparison.WorstExactGradient:G6} words-differing-from-world={differing}");

        return (lattices ? (line + string.Concat(values: comparison.Lattices.Select(selector: static lattice => $"\n    {lattice}"))) : line);
    }
}
