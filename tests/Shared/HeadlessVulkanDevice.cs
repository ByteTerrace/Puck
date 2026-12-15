using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Puck.Abstractions.Gpu;
using Puck.Memory;
using Puck.Vulkan;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Presentation;
using Xunit;

namespace Puck.Testing;

/// <summary>A device law's headless Vulkan device (<see cref="VulkanHeadlessDevice"/>). Its instance runs under the
/// Khronos validation layer as <see cref="Validation"/> says, unless the law asks otherwise, and the layer writes what it
/// finds to the device's own writer (the instance's debug output), never to the process's standard error. Disposing the
/// device destroys it and its instance, so the layer's teardown reports land too, then fails the law that owns it when
/// the writer holds any <c>[vulkan-debug] validation</c> line, naming the first; that one check is how every Vulkan
/// device law fails on a validation message. <see cref="Create(string, bool)"/> opens the host's driver and carries
/// <c>[OpensGpuDevice]</c>, so a test class that calls it carries <c>[Trait("Category", "Gpu")]</c> (GPU001) and a run
/// beside another GPU leg leaves it out with <c>--filter-not-trait Category=Gpu</c>.</summary>
internal sealed partial class HeadlessVulkanDevice : IVulkanDeviceContext, IGpuDeviceContext, IDisposable {
    private const string ValidationPrefix = "[vulkan-debug] validation ";

    private readonly ValidationOutput m_debugOutput;
    private readonly VulkanHeadlessDevice m_device;

    private bool m_disposed;

    /// <summary>Whether a device law's instance runs under the validation layer when the law does not say: the one
    /// switch every Vulkan device law follows.</summary>
    public const bool Validation = true;

    private HeadlessVulkanDevice(VulkanHeadlessDevice device, ValidationOutput debugOutput) {
        m_debugOutput = debugOutput;
        m_device = device;
    }

    public long AdapterLuid => m_device.AdapterLuid;
    public GpuDeviceCapabilities? Capabilities => m_device.Capabilities;
    public GpuDeviceIdentity? Identity => m_device.Identity;
    public VulkanInstance Instance => m_device.Instance;
    public VulkanLogicalDevice LogicalDevice => m_device.LogicalDevice;
    public GpuMemoryProfile MemoryProfile => m_device.MemoryProfile;
    public GpuMemoryReading MemoryReading => m_device.MemoryReading;
    public void RefreshMemoryReading() => m_device.RefreshMemoryReading();
    /// <summary>Gets the physical device's name, as its driver reports it.</summary>
    public string Name => m_device.Name;
    public VkPhysicalDevice PhysicalDevice => m_device.PhysicalDevice;
    public GpuDeviceServices Services => m_device.Services;
    public VulkanSurface Surface => m_device.Surface;
    /// <summary>Gets whether the instance runs under the validation layer and reports its messages to the device's
    /// writer, as the instance reports it.</summary>
    public bool IsValidated => Instance.ReportsValidation;
    /// <summary>Gets the validation messages the layer has reported for the device so far, one line each.</summary>
    public IReadOnlyList<string> ValidationMessages => m_debugOutput.Messages;

    /// <summary>Brings the device up; skips the calling law by name when the host has no Vulkan loader, driver or device
    /// with a graphics queue family, or no validation layer when the device asks for one. An instance created under
    /// validation without a reporting messenger, or a validation message during creation or teardown, fails.</summary>
    /// <param name="applicationName">The application name the instance is created with.</param>
    /// <param name="validation">Whether the instance runs under the validation layer.</param>
    /// <returns>The device, owned by the caller.</returns>
    [OpensGpuDevice]
    public static HeadlessVulkanDevice Create(string applicationName, bool validation = Validation) =>
        Create(applicationName, validation, null);

    [OpensGpuDevice]
    public static HeadlessVulkanDevice Create(string applicationName, bool validation, Action<IServiceCollection>? configure) {
        var services = new ServiceCollection()
            .AddPuckAllocator()
            .AddVulkanNativeApis()
            .AddVulkanFactories()
            .AddSingleton(implementationInstance: new VulkanRendererOptions { ApplicationName = applicationName, NameObjects = validation, Validation = (validation ? GpuValidation.Basic : GpuValidation.Off) })
            .AddSingleton(implementationInstance: new VulkanQueueSubmitter());
        configure?.Invoke(services);
        var provider = services.BuildServiceProvider();
        var debugOutput = new ValidationOutput(writer: new StringWriter());
        VulkanHeadlessDevice device;

        try {
            device = VulkanHeadlessDevice.Create(
                applicationName: applicationName,
                debugOutput: debugOutput.Writer,
                provider: provider,
                validation: (validation ? GpuValidation.Basic : GpuValidation.Off)
            );
        } catch (GpuDeviceUnavailableException exception) {
            Assert.Skip(reason: (validation
                ? $"no Vulkan loader, driver, device or validation layer: {exception.Message}"
                : $"no Vulkan loader, driver or device: {exception.Message}"));

            throw;
        } catch {
            debugOutput.AssertClean();

            throw;
        }

        var created = new HeadlessVulkanDevice(debugOutput: debugOutput, device: device);

        if (validation && !created.IsValidated) {
            created.Dispose();
            Assert.Fail(message: VulkanInstance.ValidationNotLiveLine);
        }

        return created;
    }

    /// <summary>Destroys the device and its instance, then fails the owning law when the validation layer reported any
    /// message for them, naming the first message's identifier and the message. Safe to call more than once; only the
    /// first call checks.</summary>
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        m_disposed = true;
        try {
            m_device.Dispose();
        } finally {
            m_debugOutput.AssertClean();
        }
    }

    public void WaitIdle() => m_device.WaitIdle();

    // A validation message's identifier: a valid-usage ID, a synchronization hazard, or an unassigned check.
    [GeneratedRegex(pattern: "(VUID-[A-Za-z0-9_-]+|SYNC-[A-Za-z0-9_-]+|UNASSIGNED-[A-Za-z0-9_.-]+)")]
    private static partial Regex MessageIdentifier();

    internal sealed class ValidationOutput {
        private readonly StringWriter m_writer;

        public ValidationOutput(StringWriter writer) {
            m_writer = writer;
            Writer = TextWriter.Synchronized(writer: writer);
        }

        public IReadOnlyList<string> Messages {
            get {
                string snapshot;

                // SyncTextWriter locks itself, so snapshots share the callback's write lock.
                lock (Writer) {
                    snapshot = m_writer.ToString();
                }

                return snapshot.Split(separator: '\n')
                    .Select(selector: static line => line.TrimEnd(trimChar: '\r'))
                    .Where(predicate: static line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: ValidationPrefix))
                    .ToArray();
            }
        }
        public TextWriter Writer { get; }

        public void AssertClean() {
            var messages = Messages;

            if (messages.Count != 0) {
                var identifier = MessageIdentifier().Match(input: messages[0]);

                Assert.Fail(message: $"the Vulkan validation layer reported {messages.Count} message(s) for the device, the first {(identifier.Success ? identifier.Value : "unidentified")}: {FirstInFull()}");
            }
        }
        // The first message with the lines the layer writes under it, which name the objects it concerns (a leak's
        // "VkBuffer 0x...[name]."): every line after it up to the next bracketed line of output.
        private string FirstInFull() {
            string snapshot;

            lock (Writer) {
                snapshot = m_writer.ToString();
            }

            var lines = snapshot.Split(separator: '\n').Select(selector: static line => line.TrimEnd(trimChar: '\r')).ToArray();
            var first = Array.FindIndex(array: lines, match: static line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: ValidationPrefix));
            List<string> message = [lines[first]];

            for (var index = (first + 1); ((index < lines.Length) && (lines[index].Length != 0) && !lines[index].StartsWith(value: '[')); index++) {
                message.Add(item: lines[index]);
            }

            return string.Join(separator: " ", values: message);
        }
    }
}
