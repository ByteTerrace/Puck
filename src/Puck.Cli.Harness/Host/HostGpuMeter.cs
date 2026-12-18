using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Puck.Cli.Host;

/// <summary>What the machine's GPU holds in dedicated (video) memory at one reading.</summary>
/// <param name="TotalGb">The largest adapter's dedicated memory capacity, in gigabytes.</param>
/// <param name="UsedGb">The dedicated memory in use on the busiest adapter, in gigabytes.</param>
public readonly record struct HostDeviceMemory(double TotalGb, double UsedGb);

/// <summary>
/// Reads dedicated memory for <see cref="HostLoadThresholds.DeviceHasHeadroom"/> without opening a device. Windows
/// reports adapter usage through Performance Data Helper and the driver records capacity in the registry. Process
/// counters count a shared allocation once for each process using it and cannot measure device headroom.
/// Other platforms and unavailable counters give an unmeasured reading.
/// </summary>
public sealed partial class HostGpuMeter {
    private const string CounterPath = @"\GPU Adapter Memory(*)\Dedicated Usage";
    private const double BytesPerGb = 1073741824.0;
    private const string AdapterClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const uint FormatLarge = 0x00000400;
    private const uint MoreData = 0x800007D2;
    private const uint Success = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem {
        public nint Name;
        public uint Status;
        public long Value;
    }

    [LibraryImport(libraryName: "pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhOpenQueryW(string? dataSource, nint userData, out nint query);
    [LibraryImport(libraryName: "pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounterW(nint query, string fullCounterPath, nint userData, out nint counter);
    [LibraryImport(libraryName: "pdh.dll")]
    private static partial uint PdhCollectQueryData(nint query);
    [LibraryImport(libraryName: "pdh.dll")]
    private static partial uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bufferSize, out uint itemCount, nint itemBuffer);
    [LibraryImport(libraryName: "pdh.dll")]
    private static partial uint PdhCloseQuery(nint query);

    private nint m_query;
    private nint m_counter;
    private bool m_failed;
    private double m_totalGb = double.NaN;

    ~HostGpuMeter() {
        if (m_query != 0) { _ = PdhCloseQuery(query: m_query); }
    }

    private bool Open(string path) {
        if (m_query != 0) { return true; }
        if (m_failed) { return false; }
        if ((PdhOpenQueryW(dataSource: null, userData: 0, query: out var query) != Success)) { m_failed = true; return false; }
        if ((PdhAddEnglishCounterW(query: query, fullCounterPath: path, userData: 0, counter: out var counter) != Success)) {
            _ = PdhCloseQuery(query: query);
            m_failed = true;

            return false;
        }
        m_query = query;
        m_counter = counter;

        return true;
    }

    // The dedicated video memory the largest adapter has, from the display driver's registry record; NaN when the machine
    // records none.
    private static double Capacity() {
        if (!OperatingSystem.IsWindows()) { return double.NaN; }

        var largest = 0L;

        try {
            using var adapters = Registry.LocalMachine.OpenSubKey(name: AdapterClass);

            // The class holds one key per adapter beside keys the system keeps to itself, which refuse a read.
            foreach (var name in (adapters?.GetSubKeyNames() ?? [])) {
                try {
                    using var adapter = adapters!.OpenSubKey(name: name);

                    if (adapter?.GetValue(name: "HardwareInformation.qwMemorySize") is { } value) {
                        largest = Math.Max(val1: largest, val2: (value is long qword ? qword : (value is byte[] { Length: 8 } bytes ? BitConverter.ToInt64(value: bytes) : 0L)));
                    }
                } catch (Exception exception) when ((exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)) { }
            }
        } catch (Exception exception) when ((exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)) {
            return double.NaN;
        }

        return ((largest > 0) ? (largest / BytesPerGb) : double.NaN);
    }

    /// <summary>Reads the dedicated video memory now.</summary>
    /// <returns>The reading, or <see langword="null"/> when the platform reports none.</returns>
    public HostDeviceMemory? Read() {
        if (!OperatingSystem.IsWindows()) { return null; }
        if (double.IsNaN(d: m_totalGb)) { m_totalGb = Capacity(); }

        return Read(totalGb: m_totalGb, counters: Counters);
    }

    private IEnumerable<(string? Instance, long Bytes)> Counters(string path) {
        if (!Open(path: path) || (PdhCollectQueryData(query: m_query) != Success)) { return []; }

        uint size = 0;

        if (PdhGetFormattedCounterArrayW(counter: m_counter, format: FormatLarge, bufferSize: ref size, itemCount: out var count, itemBuffer: 0) != MoreData) { return []; }

        var buffer = Marshal.AllocHGlobal(cb: checked((int)size));

        try {
            if (PdhGetFormattedCounterArrayW(counter: m_counter, format: FormatLarge, bufferSize: ref size, itemCount: out count, itemBuffer: buffer) != Success) { return []; }

            var readings = new List<(string? Instance, long Bytes)>();

            for (var index = 0; (index < count); index++) {
                var item = Marshal.PtrToStructure<CounterItem>(ptr: (buffer + (index * Marshal.SizeOf<CounterItem>())));

                if (item.Status is (0 or 1)) { readings.Add(item: (Marshal.PtrToStringUni(ptr: item.Name), item.Value)); }
            }

            return readings;
        } finally {
            Marshal.FreeHGlobal(hglobal: buffer);
        }
    }

    /// <summary>Reads one dedicated usage counter per physical GPU. Linked GPUs share an adapter LUID.
    /// Combine their bytes within that LUID and take the busiest adapter.</summary>
    /// <param name="totalGb">The largest recorded capacity, in gigabytes.</param>
    /// <param name="counters">The valid instances and bytes for an English counter path.</param>
    /// <returns>The reading, or <see langword="null"/> without both a capacity and an adapter reading.</returns>
    public static HostDeviceMemory? Read(double totalGb, Func<string, IEnumerable<(string? Instance, long Bytes)>> counters) {
        if (!double.IsFinite(d: totalGb) || (totalGb <= 0)) { return null; }

        var adapters = new Dictionary<string, long>(comparer: StringComparer.OrdinalIgnoreCase);

        foreach (var (instance, bytes) in counters(CounterPath)) {
            // luid_<high>_<low>_phys_<n>. Neither an aggregate nor a process instance identifies a physical GPU.
            if ((bytes < 0) || (instance is null) || !instance.StartsWith(value: "luid_", comparisonType: StringComparison.OrdinalIgnoreCase)) { continue; }
            var phys = instance.IndexOf(value: "_phys_", comparisonType: StringComparison.OrdinalIgnoreCase);

            if (phys <= "luid_".Length) { continue; }
            var luid = instance[..phys];

            adapters[luid] = (adapters.GetValueOrDefault(key: luid) + bytes);
        }

        return ((adapters.Count == 0) ? null : new HostDeviceMemory(TotalGb: totalGb, UsedGb: (adapters.Values.Max() / BytesPerGb)));
    }
}
