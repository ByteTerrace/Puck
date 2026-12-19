using System.Runtime.InteropServices;
using System.Text;

namespace Puck.Laws;

/// <summary>
/// Just enough Vulkan 1.3 for the GPU laws (spec/frame.md §1): an instance, the first device of API 1.3 with a
/// graphics and compute queue, dynamic rendering and synchronization2 enabled, and
/// VK_KHR_pipeline_executable_properties when the device has it. Every entry point comes from vkGetInstanceProcAddr
/// and vkGetDeviceProcAddr. When there is no loader or no such device, a GPU law says "not run", never passes.
/// </summary>
public sealed unsafe class Gpu : IDisposable {
    /// <summary>
    /// The graphics driver, which stays loaded once this process has opened a device, and its shader compiler once it has made a pipeline: a
    /// device is opened and the shape drawn. Each law that uses a device in this process asks for it before its own work.
    /// </summary>
    public static Shared<string> Driver { get; } = new("the graphics driver", () => GpuLaws.Drawn(SpirVLaws.Shader("shape", "draw_fragment")).Device,
        keeps: 64);  // a vendor's driver and compiler: NVIDIA's keep 44 on Windows

    readonly IDisposable turn;
    readonly nint instance;
    readonly nint device;
    readonly delegate* unmanaged<nint, byte*, nint> gipa;
    readonly delegate* unmanaged<nint, byte*, nint> gdpa;
    readonly byte[] memoryProperties = new byte[1024];
    readonly List<nint> blocks = [];
    readonly List<Action> cleanup = [];

    public nint Physical { get; }
    public nint Queue { get; }
    public uint Family { get; }
    public string DeviceName { get; } = "";
    public uint DriverId { get; }
    /// <summary>True when the device is the processor itself (VK_PHYSICAL_DEVICE_TYPE_CPU), as llvmpipe and WARP are.</summary>
    public bool Software { get; }
    /// <summary>True when the device reports pipeline statistics (VK_KHR_pipeline_executable_properties).</summary>
    public bool Statistics { get; }

    Gpu(nint lib, IDisposable turn) {
        this.turn = turn;
        gipa = (delegate* unmanaged<nint, byte*, nint>)NativeLibrary.GetExport(lib, "vkGetInstanceProcAddr");
        var app = Alloc<AppInfo>();
        app->SType = 0;
        app->ApiVersion = (1u << 22) | (3u << 12);
        var ici = Alloc<InstanceInfo>();
        ici->SType = 1;
        ici->App = app;
        nint inst;
        Check(((delegate* unmanaged<InstanceInfo*, nint, nint*, int>)I(0, "vkCreateInstance"))(ici, 0, &inst), "vkCreateInstance");
        instance = inst;
        uint n = 0;
        var enumerate = (delegate* unmanaged<nint, uint*, nint*, int>)I(inst, "vkEnumeratePhysicalDevices");
        Check(enumerate(inst, &n, null), "vkEnumeratePhysicalDevices");
        var devices = new nint[n];
        fixed (nint* p = devices) {
            Check(enumerate(inst, &n, p), "vkEnumeratePhysicalDevices");
        }
        var props = (delegate* unmanaged<nint, byte*, void>)I(inst, "vkGetPhysicalDeviceProperties2");
        var queues = (delegate* unmanaged<nint, uint*, uint*, void>)I(inst, "vkGetPhysicalDeviceQueueFamilyProperties");
        foreach (var d in devices) {
            var p2 = (byte*)Alloc(1024 + 1024);
            var driver = p2 + 1024;
            *(uint*)p2 = 1000059001;                       // VkPhysicalDeviceProperties2
            *(nint*)(p2 + 8) = (nint)driver;
            *(uint*)driver = 1000196000;                   // VkPhysicalDeviceDriverProperties
            props(d, p2);
            var api = *(uint*)(p2 + 16);
            if (api < ((1u << 22) | (3u << 12))) {
                continue;
            }
            uint qn = 0;
            queues(d, &qn, null);
            var q = new uint[qn * 6];
            fixed (uint* pq = q) {
                queues(d, &qn, pq);
            }
            var family = Enumerable.Range(0, (int)qn).Cast<int?>().FirstOrDefault(i => (q[6 * i!.Value] & 3) == 3);
            if (family is null) {
                continue;
            }
            Physical = d;
            Family = (uint)family;
            DeviceName = Marshal.PtrToStringUTF8((nint)(p2 + 16 + 20))!;
            DriverId = *(uint*)(driver + 16);
            Software = *(uint*)(p2 + 16 + 16) == 4;
            break;
        }
        if (Physical == 0) {
            DeviceName = "";
            Dispose();
            throw new LawFailure("not run: no Vulkan device (no Vulkan 1.3 device with a graphics and compute queue)");
        }
        fixed (byte* m = memoryProperties) {
            ((delegate* unmanaged<nint, byte*, void>)I(inst, "vkGetPhysicalDeviceMemoryProperties"))(Physical, m);
        }
        var extensions = DeviceExtensions();
        Statistics = extensions.Contains("VK_KHR_pipeline_executable_properties");
        var prio = Alloc<float>();
        *prio = 1;
        var qci = Alloc<QueueInfo>();
        qci->SType = 2;
        qci->Family = Family;
        qci->Count = 1;
        qci->Priorities = prio;
        var v13 = Alloc<Vulkan13Features>();
        v13->SType = 53;
        v13->Synchronization2 = 1;
        v13->DynamicRendering = 1;
        var dci = Alloc<DeviceInfo>();
        dci->SType = 3;
        dci->Next = v13;
        dci->QueueInfoCount = 1;
        dci->QueueInfos = qci;
        if (Statistics) {
            var exec = Alloc<ExecFeatures>();
            exec->SType = 1000269000;
            exec->PipelineExecutableInfo = 1;
            v13->Next = exec;
            var names = (byte**)Alloc(sizeof(nint));
            names[0] = Utf8("VK_KHR_pipeline_executable_properties");
            dci->ExtensionCount = 1;
            dci->Extensions = names;
        }
        nint dev;
        Check(((delegate* unmanaged<nint, DeviceInfo*, nint, nint*, int>)I(inst, "vkCreateDevice"))(Physical, dci, 0, &dev), "vkCreateDevice");
        device = dev;
        gdpa = (delegate* unmanaged<nint, byte*, nint>)I(inst, "vkGetDeviceProcAddr");
        nint queue;
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)D("vkGetDeviceQueue"))(dev, Family, 0, &queue);
        Queue = queue;
    }

    /// <summary>
    /// Opens the loader and a device, or throws the law's "not run". The device is this run's alone on the machine until it is disposed, on the
    /// thread that opened it (<see cref="Desktop"/>).
    /// </summary>
    public static Gpu Open(TimeSpan? wait = null) {
        if (!NativeLibrary.TryLoad(OperatingSystem.IsWindows() ? "vulkan-1.dll" : "libvulkan.so.1", out var lib)) {
            throw new LawFailure("not run: no Vulkan device (the Vulkan loader is not installed)");
        }
        var turn = Desktop.Turn(wait);
        try {
            return new Gpu(lib, turn);
        } catch {
            turn.Dispose();
            throw;
        }
    }

    HashSet<string> DeviceExtensions() {
        var e = (delegate* unmanaged<nint, byte*, uint*, byte*, int>)I(instance, "vkEnumerateDeviceExtensionProperties");
        uint n = 0;
        Check(e(Physical, null, &n, null), "vkEnumerateDeviceExtensionProperties");
        var buf = new byte[n * 260];
        fixed (byte* p = buf) {
            Check(e(Physical, null, &n, p), "vkEnumerateDeviceExtensionProperties");
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < n; i++) {
                names.Add(Marshal.PtrToStringUTF8((nint)(p + 260 * i))!);
            }
            return names;
        }
    }

    public T* Alloc<T>() where T : unmanaged => (T*)Alloc(sizeof(T));

    public void* Alloc(int bytes) {
        var p = NativeMemory.AllocZeroed((nuint)bytes);
        blocks.Add((nint)p);
        return p;
    }

    public byte* Utf8(string s) {
        var b = Encoding.UTF8.GetBytes(s + "\0");
        var p = (byte*)Alloc(b.Length);
        b.CopyTo(new Span<byte>(p, b.Length));
        return p;
    }

    nint Name(nint scope, string name, delegate* unmanaged<nint, byte*, nint> get) {
        var f = get(scope, Utf8(name));
        return f != 0 ? f : throw new LawFailure($"{name} is not exported by the loader or device");
    }

    public nint I(nint inst, string name) => Name(inst, name, gipa);
    public nint D(string name) => Name(device, name, gdpa);
    public nint Device => device;

    public static void Check(int result, string what) {
        if (result != 0) {
            throw new LawFailure($"{what} returned VkResult {result}");
        }
    }

    /// <summary>Registers vkDestroy*(device, handle, null) (or vkFreeMemory), run in reverse order before the device goes.</summary>
    public void Destroy(string function, ulong handle) {
        var f = D(function);
        var d = device;
        cleanup.Add(() => ((delegate* unmanaged<nint, ulong, nint, void>)f)(d, handle, 0));
    }

    /// <summary>A memory type index with all of <paramref name="flags"/> among <paramref name="allowed"/>.</summary>
    public uint MemoryType(uint allowed, uint flags) {
        var count = BitConverter.ToUInt32(memoryProperties, 0);
        for (var i = 0; i < count; i++) {
            var f = BitConverter.ToUInt32(memoryProperties, 4 + 8 * i);
            if ((allowed & (1u << i)) != 0 && (f & flags) == flags) {
                return (uint)i;
            }
        }
        throw new LawFailure($"no memory type with flags {flags:x} among {allowed:x}");
    }

    public ulong ShaderModule(byte[] spirv) {
        var info = Alloc<ShaderModuleInfo>();
        info->SType = 16;
        info->Size = (nuint)spirv.Length;
        var code = (uint*)Alloc(spirv.Length);
        Marshal.Copy(spirv, 0, (nint)code, spirv.Length);
        info->Code = code;
        ulong m;
        Check(((delegate* unmanaged<nint, ShaderModuleInfo*, nint, ulong*, int>)D("vkCreateShaderModule"))(device, info, 0, &m), "vkCreateShaderModule");
        Destroy("vkDestroyShaderModule", m);
        return m;
    }

    /// <summary>The driver's statistics for each executable of a pipeline created with CAPTURE_STATISTICS.</summary>
    public List<(string Executable, Dictionary<string, ulong> Stats)> PipelineStatistics(ulong pipeline) {
        var result = new List<(string, Dictionary<string, ulong>)>();
        var getProps = (delegate* unmanaged<nint, PipelineInfoKhr*, uint*, ExecProps*, int>)D("vkGetPipelineExecutablePropertiesKHR");
        var getStats = (delegate* unmanaged<nint, ExecInfo*, uint*, ExecStat*, int>)D("vkGetPipelineExecutableStatisticsKHR");
        var pi = Alloc<PipelineInfoKhr>();
        pi->SType = 1000269001;
        pi->Pipeline = pipeline;
        uint n = 0;
        Check(getProps(device, pi, &n, null), "vkGetPipelineExecutablePropertiesKHR");
        var xs = (ExecProps*)Alloc(sizeof(ExecProps) * (int)n);
        for (var i = 0; i < n; i++) {
            xs[i].SType = 1000269002;
        }
        Check(getProps(device, pi, &n, xs), "vkGetPipelineExecutablePropertiesKHR");
        for (uint x = 0; x < n; x++) {
            var ei = Alloc<ExecInfo>();
            ei->SType = 1000269003;
            ei->Pipeline = pipeline;
            ei->Index = x;
            uint ns = 0;
            Check(getStats(device, ei, &ns, null), "vkGetPipelineExecutableStatisticsKHR");
            var st = (ExecStat*)Alloc(sizeof(ExecStat) * (int)ns);
            for (var i = 0; i < ns; i++) {
                st[i].SType = 1000269004;
            }
            Check(getStats(device, ei, &ns, st), "vkGetPipelineExecutableStatisticsKHR");
            var stats = new Dictionary<string, ulong>(StringComparer.Ordinal);
            for (var i = 0; i < ns; i++) {
                stats[Marshal.PtrToStringUTF8((nint)st[i].Name)!] = st[i].Format == 3 ? (ulong)BitConverter.UInt64BitsToDouble(st[i].Value) : st[i].Value;
            }
            result.Add((Marshal.PtrToStringUTF8((nint)xs[x].Name)!, stats));
        }
        return result;
    }

    public void Dispose() {
        if (device != 0) {
            ((delegate* unmanaged<nint, int>)D("vkDeviceWaitIdle"))(device);
            for (var i = cleanup.Count - 1; i >= 0; i--) {
                cleanup[i]();
            }
            ((delegate* unmanaged<nint, nint, void>)I(instance, "vkDestroyDevice"))(device, 0);
        }
        if (instance != 0) {
            ((delegate* unmanaged<nint, nint, void>)I(instance, "vkDestroyInstance"))(instance, 0);
        }
        foreach (var b in blocks) {
            NativeMemory.Free((void*)b);
        }
        blocks.Clear();
        turn.Dispose();
    }

    // Vulkan's C structures (Vulkan 1.3 specification), only the fields these laws set or read.
    [StructLayout(LayoutKind.Sequential)] public struct AppInfo { public int SType; public void* Next; public byte* Name; public uint Version; public byte* Engine; public uint EngineVersion; public uint ApiVersion; }
    [StructLayout(LayoutKind.Sequential)] public struct InstanceInfo { public int SType; public void* Next; public uint Flags; public AppInfo* App; public uint LayerCount; public byte** Layers; public uint ExtensionCount; public byte** Extensions; }
    [StructLayout(LayoutKind.Sequential)] public struct QueueInfo { public int SType; public void* Next; public uint Flags; public uint Family; public uint Count; public float* Priorities; }
    [StructLayout(LayoutKind.Sequential)] public struct DeviceInfo { public int SType; public void* Next; public uint Flags; public uint QueueInfoCount; public QueueInfo* QueueInfos; public uint LayerCount; public byte** Layers; public uint ExtensionCount; public byte** Extensions; public void* Features; }
    [StructLayout(LayoutKind.Sequential)] public struct Vulkan13Features { public int SType; public void* Next; public uint RobustImageAccess, InlineUniformBlock, InlineUpdateAfterBind, PipelineCreationCacheControl, PrivateData, DemoteToHelper, TerminateInvocation, SubgroupSizeControl, ComputeFullSubgroups, Synchronization2, AstcHdr, ZeroInitializeWorkgroupMemory, DynamicRendering, IntegerDotProduct, Maintenance4; }
    [StructLayout(LayoutKind.Sequential)] public struct ExecFeatures { public int SType; public void* Next; public uint PipelineExecutableInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct ShaderModuleInfo { public int SType; public void* Next; public uint Flags; public nuint Size; public uint* Code; }
    [StructLayout(LayoutKind.Sequential)] public struct PipelineInfoKhr { public int SType; public void* Next; public ulong Pipeline; }
    [StructLayout(LayoutKind.Sequential)] public struct ExecProps { public int SType; public void* Next; public uint Stages; public fixed byte Name[256]; public fixed byte Description[256]; public uint SubgroupSize; }
    [StructLayout(LayoutKind.Sequential)] public struct ExecInfo { public int SType; public void* Next; public ulong Pipeline; public uint Index; }
    [StructLayout(LayoutKind.Sequential)] public struct ExecStat { public int SType; public void* Next; public fixed byte Name[256]; public fixed byte Description[256]; public uint Format; public ulong Value; }
}
