using System.CommandLine;
using Puck.Abstractions.Gpu;
using Puck.Cli.Mesh;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.Vulkan.Presentation;

namespace Puck.Cli.Shaders;

/// <summary>
/// <c>puck shaders statistics</c>: creates each SDF kernel's compute pipeline, as a World creates it
/// (<see cref="SdfKernelSet.PipelineOf"/>), on a headless Vulkan device, and prints what the driver reports for it:
/// one line on standard output per kernel with <see cref="GpuPipelineStatistics.Summary"/> (registers, waves, spills,
/// private and shared memory), and the driver's every statistic (instruction counts, scheduling estimates: whatever
/// <c>VK_KHR_pipeline_executable_properties</c> carries) as one <c>[pipeline-statistics]</c> line on standard error.
/// A kernel's register pressure on any driver, and on any compile of the kernel tree, reads without booting a World. A
/// kernel that needs a capability the device lacks is skipped and named. The device lives in this assembly, so the root
/// adds the verb to <c>puck shaders</c> through <see cref="WorldsRoot.ShaderVerbs"/>.
/// </summary>
public static class StatisticsCommand {
    private const string Verb = "shaders statistics";

    /// <summary>Creates the <c>statistics</c> subverb.</summary>
    /// <returns>The subverb.</returns>
    public static Command Create() {
        var directoryOption = new Option<string?>(name: "--directory") { Description = "The directory of compiled kernels (the sdf-*.comp.spv of a kernel tree's passes); absent reads this build's deployed kernels." };
        var kernelOption = new Option<string[]>(name: "--kernel") { AllowMultipleArgumentsPerToken = true, Description = "Only these kernels, by file stem (sdf-mesh-bake-gradient); repeat it, or name several." };
        var command = new Command(
            description: "Print each SDF kernel's driver-reported registers, waves, spills and memory, created on a headless Vulkan device.",
            name: "statistics"
        ) { directoryOption, kernelOption };

        command.Detail(detail: """
            Each kernel's compute pipeline is created as a World creates it. One line per kernel on standard output
            carries its registers, waves, spills and private and shared memory; every statistic the driver reports
            (VK_KHR_pipeline_executable_properties) goes to standard error as one [pipeline-statistics] line. A kernel
            that needs a capability the device lacks is skipped and named.

            Exit codes: 0 every selected kernel's pipeline was created; 1 one failed; 2 a --kernel that names no kernel,
            an unreadable kernel tree, or no Vulkan device.
            """);
        command.SetAction(action: parseResult => Run(
            directory: parseResult.GetValue(option: directoryOption),
            only: parseResult.GetValue(option: kernelOption) ?? []
        ));

        return command;
    }

    /// <summary>Refuses a <c>--kernel</c> that names no kernel, so a misspelt stem never reads as zero kernels passing.</summary>
    /// <param name="only">The stems the caller named.</param>
    /// <returns><see cref="CliExit.Success"/> when every stem names a kernel; otherwise <see cref="CliExit.Refused"/>,
    /// naming the unknown stems.</returns>
    public static int Admit(IReadOnlyList<string> only) {
        var known = SdfKernelSet.Kernels.Select(selector: SdfKernelSet.StemOf).ToHashSet(comparer: StringComparer.Ordinal);
        var unknown = only.Where(predicate: stem => !known.Contains(item: stem)).ToArray();

        return ((unknown.Length == 0)
            ? CliExit.Success
            : CliExit.Refuse(verb: Verb, what: $"--kernel {string.Join(separator: ", ", values: unknown)}", why: $"names no kernel; the kernels are {string.Join(separator: ", ", values: known.Order(comparer: StringComparer.Ordinal))}."));
    }
    private static int Run(string? directory, string[] only) {
        if (Admit(only: only) != CliExit.Success) { return CliExit.Refused; }

        var kernelDirectory = Path.GetFullPath(path: (directory ?? SdfKernelSet.DefaultDirectory));
        SdfKernelSet kernels;

        try {
            kernels = SdfKernelSet.Load(directory: kernelDirectory, target: ShaderTarget.Spirv);
        } catch (IOException exception) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: kernelDirectory), why: exception.Message);
        }

        VulkanHeadlessDevice device;

        try {
            device = HeadlessVulkan.Create(applicationName: $"puck {Verb}", nameObjects: true, validation: false);
        } catch (GpuDeviceUnavailableException exception) {
            return CliExit.Refuse(verb: Verb, what: "the host", why: $"has no Vulkan device: {exception.Message}");
        }

        using (device) {
            var failed = false;
            var created = 0;

            Console.Out.WriteLine(value: $"{Verb}: device={device.Name} driver={device.Identity?.DriverVersion ?? "-"} kernels={CliPaths.ToDisplay(fullPath: kernelDirectory)}");
            foreach (var kernel in SdfKernelSet.Kernels) {
                var stem = SdfKernelSet.StemOf(kernel: kernel);
                var required = SdfKernelSet.RequiresOf(kernel: kernel);

                if ((only.Length != 0) && !only.Contains(value: stem, comparer: StringComparer.Ordinal)) { continue; }
                if (!(device.Capabilities?.Has(required: required) ?? (required == GpuOptionalCapabilities.None))) {
                    Console.Out.WriteLine(value: $"  {stem}: skipped, the device lacks {required}");
                    continue;
                }
                try {
                    using var module = device.Services.ShaderModuleFactory.Create(bytecode: kernels[kernel], stage: GpuShaderStage.Compute);
                    using var pipeline = device.Services.PipelineFactory.Create(
                        computeShaderModule: module,
                        description: SdfKernelSet.PipelineOf(kernel: kernel),
                        name: new GpuObjectName(index: GpuObjectName.NoIndex, owner: "shaders-statistics", part: stem)
                    );

                    created++;
                    Console.Out.WriteLine(value: $"  {stem}: {pipeline.Statistics?.Summary() ?? "statistics=none"}");
                } catch (Exception exception) when (exception is GpuCreationFaultException or InvalidOperationException or ArgumentException) {
                    failed = true;
                    Console.Out.WriteLine(value: $"  {stem}: failed: {exception.Message}");
                }
            }

            Console.Out.WriteLine(value: $"{Verb}: {created} pipelines created");
            return (failed ? CliExit.Failed : CliExit.Success);
        }
    }
}
