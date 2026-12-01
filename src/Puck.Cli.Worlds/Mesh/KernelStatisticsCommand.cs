using System.CommandLine;
using Puck.Abstractions.Gpu;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.Vulkan.Presentation;

namespace Puck.Cli.Mesh;

/// <summary>
/// <c>puck kernel-statistics</c>: creates each SDF kernel's compute pipeline, as a World creates it
/// (<see cref="SdfKernelSet.PipelineOf"/>), on a headless Vulkan device, and prints what the driver reports for it:
/// one line on standard output per kernel with <see cref="GpuPipelineStatistics.Summary"/> (registers, waves, spills,
/// private and shared memory), and the driver's every statistic (instruction counts, scheduling estimates: whatever
/// <c>VK_KHR_pipeline_executable_properties</c> carries) as one <c>[pipeline-statistics]</c> line on standard error.
/// A kernel's register pressure on any driver, and on any compile of the kernel tree, reads without booting a World. A kernel that needs a capability the device lacks is skipped and named. Exit codes: 0 every selected
/// kernel's pipeline was created; 1 one failed; 2 a usage error, an unreadable kernel tree or no device.
/// </summary>
public static class KernelStatisticsCommand {
    private const string Verb = "kernel-statistics";

    /// <summary>Creates the <c>kernel-statistics</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() {
        var directoryOption = new Option<string?>(name: "--directory") { Description = "The directory of compiled kernels (the sdf-*.comp.spv of a kernel tree's passes); absent reads this build's deployed kernels." };
        var kernelOption = new Option<string[]>(name: "--kernel") { AllowMultipleArgumentsPerToken = true, Description = "Only these kernels, by file stem (sdf-mesh-bake-gradient); repeat it, or name several." };
        var command = new Command(
            description: "Creates each SDF kernel's compute pipeline on a headless Vulkan device; each kernel's registers, waves, spills and private and shared memory print on standard output, and every statistic the driver reports on standard error. Exit 0 all created, 1 one failed, 2 an error.",
            name: Verb
        ) { directoryOption, kernelOption };

        command.SetAction(action: parseResult => Run(
            directory: parseResult.GetValue(option: directoryOption),
            only: parseResult.GetValue(option: kernelOption) ?? []
        ));

        return command;
    }

    private static int Run(string? directory, string[] only) {
        SdfKernelSet kernels;

        try {
            kernels = SdfKernelSet.Load(directory: Path.GetFullPath(path: (directory ?? SdfKernelSet.DefaultDirectory)), target: ShaderTarget.Spirv);
        } catch (IOException exception) {
            Console.Error.WriteLine(value: $"{Verb}: {exception.Message}");
            return 2;
        }

        VulkanHeadlessDevice device;

        try {
            device = HeadlessVulkan.Create(applicationName: $"puck {Verb}", nameObjects: true, validation: false);
        } catch (GpuDeviceUnavailableException exception) {
            Console.Error.WriteLine(value: $"{Verb}: no Vulkan device: {exception.Message}");
            return 2;
        }

        using (device) {
            var failed = false;
            var created = 0;

            Console.Out.WriteLine(value: $"{Verb}: device={device.Name} driver={device.Identity?.DriverVersion ?? "-"} kernels={Path.GetFullPath(path: (directory ?? SdfKernelSet.DefaultDirectory))}");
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
                        name: new GpuObjectName(index: GpuObjectName.NoIndex, owner: Verb, part: stem)
                    );

                    created++;
                    Console.Out.WriteLine(value: $"  {stem}: {pipeline.Statistics?.Summary() ?? "statistics=none"}");
                } catch (Exception exception) when (exception is GpuCreationFaultException or InvalidOperationException or ArgumentException) {
                    failed = true;
                    Console.Out.WriteLine(value: $"  {stem}: failed: {exception.Message}");
                }
            }

            Console.Out.WriteLine(value: $"{Verb}: {created} pipelines created");
            return (failed ? 1 : 0);
        }
    }
}
