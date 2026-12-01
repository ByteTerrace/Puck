using System.Buffers.Text;
using Microsoft.Win32.SafeHandles;

namespace Puck.Hosting.Telemetry;

/// <summary>
/// Reads an AMD adapter on Linux through the attributes the <c>amdgpu</c> kernel driver exposes under
/// <c>/sys/class/drm/card*/device</c>: <c>pp_dpm_sclk</c> and <c>pp_dpm_mclk</c> (each clock's levels, the active one
/// marked <c>*</c>), <c>gpu_busy_percent</c> and <c>mem_busy_percent</c>, and its hwmon directory's <c>freq1_input</c> and
/// <c>freq2_input</c> (graphics and memory clock, hertz), <c>power1_input</c> or <c>power1_average</c> and <c>power1_cap</c>
/// (microwatts) and <c>temp2_input</c> or <c>temp1_input</c> (junction or edge, millidegrees Celsius). Units and meanings are
/// the driver's (<c>drivers/gpu/drm/amd/pm/amdgpu_pm.c</c>) and the hwmon ABI's (<c>Documentation/hwmon/sysfs-interface.rst</c>).
/// An attribute the driver does not offer reads as unknown. The driver names no clock-event reasons or performance states
/// in these files, so those read as unknown.
/// </summary>
internal sealed class AmdgpuAdapterTelemetry : IAdapterTelemetry {
    private const string DrmClass = "/sys/class/drm";
    private const string AmdVendor = "0x1002";

    private readonly Attribute? m_graphicsClock;
    private readonly Attribute? m_memoryClock;
    private readonly Attribute? m_power;
    private readonly Attribute? m_busy;
    private readonly Attribute? m_memoryBusy;
    private readonly Attribute? m_temperature;
    private readonly Lock m_gate = new();
    private bool m_disposed;

    private AmdgpuAdapterTelemetry(string device, string? hwmon, AdapterTelemetryInfo info) {
        Info = info;
        m_busy = Attribute.Open(path: Path.Combine(path1: device, path2: "gpu_busy_percent"));
        m_memoryBusy = Attribute.Open(path: Path.Combine(path1: device, path2: "mem_busy_percent"));

        if (hwmon is not null) {
            m_graphicsClock = Attribute.Open(path: Path.Combine(path1: hwmon, path2: "freq1_input"));
            m_memoryClock = Attribute.Open(path: Path.Combine(path1: hwmon, path2: "freq2_input"));
            // power1_input is the instantaneous draw; older drivers and some parts offer only the average.
            m_power = (Attribute.Open(path: Path.Combine(path1: hwmon, path2: "power1_input")) ?? Attribute.Open(path: Path.Combine(path1: hwmon, path2: "power1_average")));
            // The junction (hotspot) sensor is the one the driver's thermal limits act on; parts without it report the edge.
            m_temperature = (Attribute.Open(path: Path.Combine(path1: hwmon, path2: "temp2_input")) ?? Attribute.Open(path: Path.Combine(path1: hwmon, path2: "temp1_input")));
        }
    }

    /// <inheritdoc/>
    public AdapterTelemetryInfo Info { get; }

    // Opens the amdgpu adapter: the busiest of the machine's amdgpu cards, since the driver's attributes carry no product
    // name to match the renderer's against; the renderer's name, when given, names the adapter in the reading's info.
    internal static bool TryOpen(string? adapter, out IAdapterTelemetry? telemetry, out string reason) {
        telemetry = null;
        reason = string.Empty;

        if (!OperatingSystem.IsLinux()) {
            reason = "amdgpu attributes exist only on Linux";

            return false;
        }
        if (!Directory.Exists(path: DrmClass)) {
            reason = $"{DrmClass} does not exist";

            return false;
        }

        string? chosen = null;
        var busiest = -1L;

        foreach (var card in Directory.EnumerateDirectories(path: DrmClass, searchPattern: "card*")) {
            var device = Path.Combine(path1: card, path2: "device");

            // card0-DP-1 and the like are connectors of a card, not cards.
            if (Path.GetFileName(path: card).Contains(value: '-') || !IsAmdgpu(device: device)) { continue; }

            using var busy = Attribute.Open(path: Path.Combine(path1: device, path2: "gpu_busy_percent"));
            var load = (busy?.ReadInteger() ?? 0L);

            if ((chosen is null) || (load > busiest)) {
                chosen = device;
                busiest = load;
            }
        }
        if (chosen is null) {
            reason = "no card is driven by amdgpu";

            return false;
        }

        var hwmon = (Directory.Exists(path: Path.Combine(path1: chosen, path2: "hwmon")) ? Directory.EnumerateDirectories(path: Path.Combine(path1: chosen, path2: "hwmon"), searchPattern: "hwmon*").FirstOrDefault() : null);
        var cap = ((hwmon is null) ? null : ReadOnce(path: Path.Combine(path1: hwmon, path2: "power1_cap")));
        var name = ((adapter is { Length: > 0 }) ? adapter : (MarketingName(device: chosen) ?? $"amdgpu {ReadText(path: Path.Combine(path1: chosen, path2: "device"))}"));

        telemetry = new AmdgpuAdapterTelemetry(
            device: chosen,
            hwmon: hwmon,
            info: new AdapterTelemetryInfo(
                Provider: "amdgpu",
                Adapter: name,
                MaxGraphicsClockMhz: HighestLevelMhz(path: Path.Combine(path1: chosen, path2: "pp_dpm_sclk")),
                MaxMemoryClockMhz: HighestLevelMhz(path: Path.Combine(path1: chosen, path2: "pp_dpm_mclk")),
                PowerLimitWatts: ((cap is { } microwatts) ? (microwatts / 1_000_000.0) : null),
                Unavailable: null
            )
        );

        return true;
    }

    private static bool IsAmdgpu(string device) {
        if (ReadText(path: Path.Combine(path1: device, path2: "vendor")) != AmdVendor) { return false; }

        var driver = new FileInfo(fileName: Path.Combine(path1: device, path2: "driver")).LinkTarget;

        return (driver is not null) && (Path.GetFileName(path: driver) == "amdgpu");
    }

    // The product name libdrm's amdgpu.ids database gives a device and revision, which is where the Vulkan driver takes the
    // name it reports from, so a host reads the adapter's name before any device opens. Lines read
    // "<device id>, <revision>, <name>"; a line starting with '#' is a comment. Null when no database lists the part.
    private static string? MarketingName(string device) {
        var id = ReadText(path: Path.Combine(path1: device, path2: "device"));
        var revision = ReadText(path: Path.Combine(path1: device, path2: "revision"));

        if ((id is null) || (revision is null)) { return null; }

        id = id.Replace(oldValue: "0x", newValue: string.Empty, comparisonType: StringComparison.OrdinalIgnoreCase);
        revision = revision.Replace(oldValue: "0x", newValue: string.Empty, comparisonType: StringComparison.OrdinalIgnoreCase);
        foreach (var database in IdDatabases) {
            if (!File.Exists(path: database)) { continue; }
            try {
                foreach (var line in File.ReadLines(path: database)) {
                    var parts = line.Split(separator: ',', count: 3, options: StringSplitOptions.TrimEntries);

                    if ((parts.Length == 3) && !line.StartsWith(value: '#') && string.Equals(a: parts[0], b: id, comparisonType: StringComparison.OrdinalIgnoreCase) && string.Equals(a: parts[1], b: revision, comparisonType: StringComparison.OrdinalIgnoreCase)) {
                        return parts[2];
                    }
                }
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                // An unreadable database is as absent as a missing one.
            }
        }

        return null;
    }

    private static readonly string[] IdDatabases = ["/usr/share/libdrm/amdgpu.ids", "/usr/local/share/libdrm/amdgpu.ids", "/opt/amdgpu/share/libdrm/amdgpu.ids"];

    private static string? ReadText(string path) {
        try {
            return File.ReadAllText(path: path).Trim();
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return null;
        }
    }

    private static long? ReadOnce(string path) {
        using var attribute = Attribute.Open(path: path);

        return attribute?.ReadInteger();
    }

    // The highest level of a pp_dpm clock file, whose lines read "<index>: <clock>Mhz", with " *" after the active one.
    private static double? HighestLevelMhz(string path) {
        var text = ReadText(path: path);

        if (text is null) { return null; }

        double? highest = null;

        foreach (var line in text.Split(separator: '\n')) {
            var colon = line.IndexOf(value: ':');
            var unit = line.IndexOf(value: "Mhz", comparisonType: StringComparison.OrdinalIgnoreCase);

            if ((colon < 0) || (unit <= colon)) { continue; }
            if (long.TryParse(s: line.AsSpan(start: (colon + 1), length: (unit - colon - 1)).Trim(), result: out var megahertz) && ((highest is null) || (megahertz > highest))) {
                highest = megahertz;
            }
        }

        return highest;
    }

    /// <inheritdoc/>
    public AdapterTelemetryReading Read() {
        lock (m_gate) {
            if (m_disposed) { return default; }

            return new AdapterTelemetryReading(
                ClockEvents: null,
                GraphicsClockMhz: (m_graphicsClock?.ReadInteger() / 1_000_000.0),
                MemoryClockMhz: (m_memoryClock?.ReadInteger() / 1_000_000.0),
                MemoryUtilizationPercent: m_memoryBusy?.ReadInteger(),
                PerformanceState: null,
                PowerWatts: (m_power?.ReadInteger() / 1_000_000.0),
                TemperatureCelsius: (m_temperature?.ReadInteger() / 1000.0),
                UtilizationPercent: m_busy?.ReadInteger()
            );
        }
    }

    /// <inheritdoc/>
    public void Dispose() {
        lock (m_gate) {
            if (m_disposed) { return; }

            m_disposed = true;
            m_graphicsClock?.Dispose();
            m_memoryClock?.Dispose();
            m_power?.Dispose();
            m_busy?.Dispose();
            m_memoryBusy?.Dispose();
            m_temperature?.Dispose();
        }
    }

    // One kernel attribute file, held open and read from its start on every reading: the kernel regenerates an attribute's
    // text on each read at offset zero, so a held handle reads the current value without reopening the file or allocating.
    private sealed class Attribute : IDisposable {
        private readonly SafeFileHandle m_handle;

        private Attribute(SafeFileHandle handle) => m_handle = handle;

        public static Attribute? Open(string path) {
            try {
                return new Attribute(handle: File.OpenHandle(path: path, mode: FileMode.Open, access: FileAccess.Read, share: FileShare.ReadWrite));
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                return null;
            }
        }

        // The attribute's leading integer, or null when the read fails (a driver refuses some reads while the adapter is
        // suspended) or holds no integer.
        public long? ReadInteger() {
            Span<byte> buffer = stackalloc byte[32];
            int count;

            try {
                count = RandomAccess.Read(handle: m_handle, buffer: buffer, fileOffset: 0);
            } catch (IOException) {
                return null;
            }

            return (Utf8Parser.TryParse(source: buffer[..count].TrimStart((byte)' '), value: out long value, bytesConsumed: out _) ? value : null);
        }

        public void Dispose() => m_handle.Dispose();
    }
}
