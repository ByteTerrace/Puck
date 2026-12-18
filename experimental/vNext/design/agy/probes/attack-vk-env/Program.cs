// Attack probe for core.md section 5/6/12(c): (1) true cold pipeline creation with SPIR-V the driver has never
// seen, against the design's "cold median 25 us"; (2) what the process loads and allocates outside any budget
// (M3, M6); (3) whether the present-timing and pipeline-statistics extensions the design relies on exist here;
// (4) what "VGPR <= 224" can be checked against: only the driver's own post-compile statistics.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using static VulkanRawSpirvProbe.Vk;

namespace AttackVkEnv;

internal static unsafe class Program
{
    const int ST_PIPE_EXEC_FEATURES = 1000269000, ST_PIPELINE_INFO = 1000269001, ST_EXEC_PROPS = 1000269002, ST_EXEC_INFO = 1000269003, ST_EXEC_STAT = 1000269004;

    struct VkExtensionProperties { public fixed byte name[256]; public uint spec; }
    struct VkLayerProperties { public fixed byte name[256]; public uint spec, impl; public fixed byte desc[256]; }
    struct PipeExecFeatures { public int sType; public void* pNext; public uint pipelineExecutableInfo; }
    struct PipelineInfo { public int sType; public void* pNext; public ulong pipeline; }
    struct ExecProps { public int sType; public void* pNext; public uint stages; public fixed byte name[256]; public fixed byte desc[256]; public uint subgroupSize; }
    struct ExecInfo { public int sType; public void* pNext; public ulong pipeline; public uint index; }
    [StructLayout(LayoutKind.Sequential)]
    struct ExecStat { public int sType; public void* pNext; public fixed byte name[256]; public fixed byte desc[256]; public uint format; public uint pad; public ulong value; }

    static void Check(int r, string op) { if (r != 0) throw new InvalidOperationException($"{op} -> VkResult {r}"); }
    static string Str(byte* p) => Marshal.PtrToStringUTF8((nint)p) ?? "";

    // Same shape as probes/vulkan-raw-spirv EmitSpirv16Compute, with the multiplier constant made a parameter so
    // each call yields SPIR-V bytes no driver cache has seen.
    static bool s_designInterface;
    static byte[] ToBytes(uint[] w) { var b = new byte[w.Length * 4]; Buffer.BlockCopy(w, 0, b, 0, b.Length); return b; }
    static uint[] Spirv(uint k, bool design) { bool keep = s_designInterface; s_designInterface = design; try { return Spirv(k); } finally { s_designInterface = keep; } }
    static uint[] Spirv(uint k)
    {
        var w = new List<uint>(170); uint next = 1; uint Id() => next++;
        void I(ushort op, params uint[] o) { w.Add(((uint)(1 + o.Length) << 16) | op); w.AddRange(o); }
        uint tVoid = Id(), tFn = Id(), tU32 = Id(), tBool = Id(), tV3 = Id(), pInV3 = Id(), pInU32 = Id(), tRt = Id(), tBuf = Id(), pSbBuf = Id(), pSbU32 = Id();
        uint c0 = Id(), cK = Id(), c7 = Id(), c64 = Id(), vGid = Id(), vOut = Id(), fMain = Id(), lEntry = Id(), xPtr = Id(), xVal = Id(), xCond = Id(), lThen = Id(), xMul = Id(), xAdd = Id(), xElem = Id(), lMerge = Id();
        w.AddRange([0x07230203, 0x00010600, 0, 0, 0]);
        I(17, 1); I(14, 0, 1); if (s_designInterface) I(15, 5, fMain, 0x6E69616D, 0, vGid); else I(15, 5, fMain, 0x6E69616D, 0, vGid, vOut); // SPIR-V >= 1.4: interface lists every global the entry point uses
        I(16, fMain, 17, 64, 1, 1);
        I(71, vGid, 11, 28); I(71, tRt, 6, 4); I(71, tBuf, 2); I(72, tBuf, 0, 35, 0); I(71, vOut, 34, 0); I(71, vOut, 33, 0);
        I(19, tVoid); I(33, tFn, tVoid); I(21, tU32, 32, 0); I(20, tBool); I(23, tV3, tU32, 3); I(32, pInV3, 1, tV3); I(32, pInU32, 1, tU32);
        I(29, tRt, tU32); I(30, tBuf, tRt); I(32, pSbBuf, 12, tBuf); I(32, pSbU32, 12, tU32);
        I(43, tU32, c0, 0); I(43, tU32, cK, k); I(43, tU32, c7, 7); I(43, tU32, c64, 64); I(59, pInV3, vGid, 1); I(59, pSbBuf, vOut, 12);
        I(54, tVoid, fMain, 0, tFn); I(248, lEntry); I(65, pInU32, xPtr, vGid, c0); I(61, tU32, xVal, xPtr); I(176, tBool, xCond, xVal, c64);
        I(247, lMerge, 0); I(250, xCond, lThen, lMerge); I(248, lThen); I(132, tU32, xMul, xVal, cK); I(128, tU32, xAdd, xMul, c7);
        I(65, pSbU32, xElem, vOut, c0, xVal); I(62, xElem, xAdd); I(249, lMerge); I(248, lMerge); I(253); I(56);
        w[3] = next; return w.ToArray();
    }

    static long Priv() { var p = Process.GetCurrentProcess(); p.Refresh(); return p.PrivateMemorySize64; }
    static HashSet<string> Modules() { var s = new HashSet<string>(StringComparer.OrdinalIgnoreCase); foreach (ProcessModule m in Process.GetCurrentProcess().Modules) s.Add(m.FileName); return s; }

    public static int Main(string[] args)
    {
        s_designInterface = args.Length > 0 && args[0] == "design-interface";
        if (args.Length > 1 && args[0] == "dump") { File.WriteAllBytes(args[1] + ".design.spv", ToBytes(Spirv(7, true))); File.WriteAllBytes(args[1] + ".fixed.spv", ToBytes(Spirv(7, false))); return 0; }
        Console.WriteLine($"probe=attack-vk-env os={RuntimeInformation.OSDescription} entry_point_interface={(s_designInterface ? "design (Input only)" : "fixed (Input + StorageBuffer)")}");
        var mods0 = Modules(); long priv0 = Priv(); int thr0 = Process.GetCurrentProcess().Threads.Count;
        nint lib = NativeLibrary.Load(OperatingSystem.IsWindows() ? "vulkan-1.dll" : "libvulkan.so.1");
        var gipa = (delegate* unmanaged<nint, byte*, nint>)NativeLibrary.GetExport(lib, "vkGetInstanceProcAddr");
        nint P(nint inst, string n) { var b = Encoding.ASCII.GetBytes(n + "\0"); fixed (byte* p = b) { nint f = gipa(inst, p); if (f == 0) throw new MissingMethodException(n); return f; } }

        // Instance layers visible to the loader (implicit + explicit)
        var enumLayers = (delegate* unmanaged<uint*, VkLayerProperties*, int>)P(0, "vkEnumerateInstanceLayerProperties");
        uint nl = 0; enumLayers(&nl, null); var layers = new VkLayerProperties[nl];
        fixed (VkLayerProperties* plp = layers) enumLayers(&nl, plp);
        var layerNames = new List<string>(); for (int i = 0; i < nl; i++) fixed (byte* n = layers[i].name) layerNames.Add(Str(n));
        Console.WriteLine($"instance_layers_visible={nl} [{string.Join(",", layerNames)}]");

        var createInstance = (delegate* unmanaged<VkInstanceCreateInfo*, void*, nint*, int>)P(0, "vkCreateInstance");
        var app = new VkApplicationInfo { sType = VK_STRUCTURE_TYPE_APPLICATION_INFO, apiVersion = VK_API_VERSION_1_3 };
        var ici = new VkInstanceCreateInfo { sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO, pApplicationInfo = &app };
        nint inst; Check(createInstance(&ici, null, &inst), "vkCreateInstance");
        long priv1 = Priv();

        var enumPhys = (delegate* unmanaged<nint, uint*, nint*, int>)P(inst, "vkEnumeratePhysicalDevices");
        var getProps = (delegate* unmanaged<nint, VkPhysicalDeviceProperties*, void>)P(inst, "vkGetPhysicalDeviceProperties");
        var getQf = (delegate* unmanaged<nint, uint*, VkQueueFamilyProperties*, void>)P(inst, "vkGetPhysicalDeviceQueueFamilyProperties");
        var enumDevExt = (delegate* unmanaged<nint, byte*, uint*, VkExtensionProperties*, int>)P(inst, "vkEnumerateDeviceExtensionProperties");
        var createDevice = (delegate* unmanaged<nint, VkDeviceCreateInfo*, void*, nint*, int>)P(inst, "vkCreateDevice");
        var gdpa = (delegate* unmanaged<nint, byte*, nint>)P(inst, "vkGetDeviceProcAddr");
        uint ng = 0; enumPhys(inst, &ng, null); var gpus = new nint[ng]; fixed (nint* pg = gpus) enumPhys(inst, &ng, pg);
        nint phys = gpus[0]; VkPhysicalDeviceProperties props = default;
        var gpuNames = new List<string>();
        foreach (var g in gpus) { VkPhysicalDeviceProperties pp; getProps(g, &pp); gpuNames.Add($"{Str(pp.deviceName)}(type={pp.deviceType})"); if (pp.deviceType == 2) { phys = g; props = pp; } }
        if (props.apiVersion == 0) getProps(phys, &props);
        Console.WriteLine($"physical_devices={ng} [{string.Join(",", gpuNames)}] using=\"{Str(props.deviceName)}\" driverVersion=0x{props.driverVersion:X}");

        uint ne = 0; enumDevExt(phys, null, &ne, null); var exts = new VkExtensionProperties[ne];
        fixed (VkExtensionProperties* pe = exts) enumDevExt(phys, null, &ne, pe);
        var extSet = new HashSet<string>(); for (int i = 0; i < ne; i++) fixed (byte* n = exts[i].name) extSet.Add(Str(n));
        foreach (var e in new[] { "VK_KHR_swapchain", "VK_GOOGLE_display_timing", "VK_KHR_present_id", "VK_KHR_present_wait", "VK_KHR_present_id2", "VK_KHR_present_wait2", "VK_EXT_present_timing", "VK_KHR_pipeline_executable_properties", "VK_AMD_shader_info" })
            Console.WriteLine($"device_ext {e}={(extSet.Contains(e) ? "yes" : "NO")}");

        uint nq = 0; getQf(phys, &nq, null); var qfs = new VkQueueFamilyProperties[nq]; fixed (VkQueueFamilyProperties* pq = qfs) getQf(phys, &nq, pq);
        uint qf = 0; for (uint i = 0; i < nq; i++) if ((qfs[i].queueFlags & VK_QUEUE_COMPUTE_BIT) != 0) { qf = i; break; }
        float prio = 1; var qci = new VkDeviceQueueCreateInfo { sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO, queueFamilyIndex = qf, queueCount = 1, pQueuePriorities = &prio };
        bool haveStats = extSet.Contains("VK_KHR_pipeline_executable_properties");
        var feat = new PipeExecFeatures { sType = ST_PIPE_EXEC_FEATURES, pipelineExecutableInfo = 1 };
        byte[] extName = "VK_KHR_pipeline_executable_properties\0"u8.ToArray();
        nint devTmp;
        fixed (byte* pn = extName)
        {
            byte* pp = pn;
            var dci = new VkDeviceCreateInfo { sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO, pNext = haveStats ? &feat : null, queueCreateInfoCount = 1, pQueueCreateInfos = &qci, enabledExtensionCount = haveStats ? 1u : 0u, ppEnabledExtensionNames = &pp };
            Check(createDevice(phys, &dci, null, &devTmp), "vkCreateDevice");
        }
        nint dev = devTmp;
        long priv2 = Priv(); int thr2 = Process.GetCurrentProcess().Threads.Count;
        nint D(string n) { var b = Encoding.ASCII.GetBytes(n + "\0"); fixed (byte* p = b) { nint f = gdpa(dev, p); if (f == 0) throw new MissingMethodException(n); return f; } }

        var createSm = (delegate* unmanaged<nint, VkShaderModuleCreateInfo*, void*, ulong*, int>)D("vkCreateShaderModule");
        var destroySm = (delegate* unmanaged<nint, ulong, void*, void>)D("vkDestroyShaderModule");
        var createDsl = (delegate* unmanaged<nint, VkDescriptorSetLayoutCreateInfo*, void*, ulong*, int>)D("vkCreateDescriptorSetLayout");
        var createPl = (delegate* unmanaged<nint, VkPipelineLayoutCreateInfo*, void*, ulong*, int>)D("vkCreatePipelineLayout");
        var createCp = (delegate* unmanaged<nint, ulong, uint, VkComputePipelineCreateInfo*, void*, ulong*, int>)D("vkCreateComputePipelines");
        var destroyP = (delegate* unmanaged<nint, ulong, void*, void>)D("vkDestroyPipeline");
        var dslb = new VkDescriptorSetLayoutBinding { binding = 0, descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, descriptorCount = 1, stageFlags = VK_SHADER_STAGE_COMPUTE_BIT };
        var dslci = new VkDescriptorSetLayoutCreateInfo { sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO, bindingCount = 1, pBindings = &dslb };
        ulong dsl; Check(createDsl(dev, &dslci, null, &dsl), "dsl");
        var plci = new VkPipelineLayoutCreateInfo { sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO, setLayoutCount = 1, pSetLayouts = &dsl };
        ulong plTmp; Check(createPl(dev, &plci, null, &plTmp), "pl"); ulong pl = plTmp;
        byte[] entry = "main\0"u8.ToArray();

        ulong Build(uint k, uint flags, out double us)
        {
            uint[] spv = Spirv(k);
            fixed (uint* ps = spv) fixed (byte* pe = entry)
            {
                long t0 = Stopwatch.GetTimestamp();
                var smci = new VkShaderModuleCreateInfo { sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO, codeSize = (nuint)(spv.Length * 4), pCode = ps };
                ulong sm; Check(createSm(dev, &smci, null, &sm), "sm");
                var cpci = new VkComputePipelineCreateInfo { sType = VK_STRUCTURE_TYPE_COMPUTE_PIPELINE_CREATE_INFO, flags = flags, stage = new VkPipelineShaderStageCreateInfo { sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO, stage = VK_SHADER_STAGE_COMPUTE_BIT, module = sm, pName = pe }, layout = pl };
                ulong pipe; Check(createCp(dev, 0, 1, &cpci, null, &pipe), "cp");
                us = (Stopwatch.GetTimestamp() - t0) * 1e6 / Stopwatch.Frequency;
                destroySm(dev, sm, null);
                return pipe;
            }
        }

        // (1) never-seen SPIR-V each time (k derived from the wall clock so reruns also miss the on-disk cache)
        uint seed = (uint)(DateTime.UtcNow.Ticks & 0x7FFFFFF) | 0x10000;
        var unique = new double[10]; for (int i = 0; i < unique.Length; i++) destroyP(dev, Build(seed + (uint)i * 2 + 1, 0, out unique[i]), null);
        var repeat = new double[10]; for (int i = 0; i < repeat.Length; i++) destroyP(dev, Build(seed + 1, 0, out repeat[i]), null);
        double[] su = (double[])unique.Clone(), sr = (double[])repeat.Clone(); Array.Sort(su); Array.Sort(sr);
        Console.WriteLine($"pipeline_create_us unique_spirv_x10 median={su[5]:F1} min={su[0]:F1} max={su[^1]:F1} | same_spirv_x10 median={sr[5]:F1} min={sr[0]:F1} max={sr[^1]:F1} (no VkPipelineCache in either)");

        // (4) the driver's own post-compile statistics: the only place a register count exists
        if (haveStats)
        {
            var getExecProps = (delegate* unmanaged<nint, PipelineInfo*, uint*, ExecProps*, int>)D("vkGetPipelineExecutablePropertiesKHR");
            var getExecStats = (delegate* unmanaged<nint, ExecInfo*, uint*, ExecStat*, int>)D("vkGetPipelineExecutableStatisticsKHR");
            ulong pipe = Build(seed + 99, 0x40 /*CAPTURE_STATISTICS*/, out _);
            var pi = new PipelineInfo { sType = ST_PIPELINE_INFO, pipeline = pipe };
            uint nx = 0; getExecProps(dev, &pi, &nx, null);
            var xs = new ExecProps[nx]; for (int i = 0; i < nx; i++) xs[i].sType = ST_EXEC_PROPS;
            fixed (ExecProps* px = xs) getExecProps(dev, &pi, &nx, px);
            for (uint x = 0; x < nx; x++)
            {
                var ei = new ExecInfo { sType = ST_EXEC_INFO, pipeline = pipe, index = x };
                uint ns = 0; getExecStats(dev, &ei, &ns, null);
                var st = new ExecStat[ns]; for (int i = 0; i < ns; i++) st[i].sType = ST_EXEC_STAT;
                fixed (ExecStat* pst = st) getExecStats(dev, &ei, &ns, pst);
                var parts = new List<string>();
                for (int i = 0; i < ns; i++) fixed (byte* n = st[i].name) parts.Add($"{Str(n)}={(st[i].format == 3 ? BitConverter.Int64BitsToDouble((long)st[i].value).ToString("F2") : st[i].value.ToString())}");
                fixed (byte* xn = xs[x].name) Console.WriteLine($"pipeline_executable[{x}] name=\"{Str(xn)}\" stats: {string.Join("; ", parts)}");
            }
            destroyP(dev, pipe, null);
        }

        long priv3 = Priv();
        var added = Modules(); added.ExceptWith(mods0);
        var names = added.Select(Path.GetFileName).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        Console.WriteLine($"private_bytes_MiB before_loader={priv0 / 1048576.0:F1} after_vkCreateInstance={priv1 / 1048576.0:F1} after_vkCreateDevice={priv2 / 1048576.0:F1} after_21_pipelines_created_and_destroyed={priv3 / 1048576.0:F1}");
        Console.WriteLine($"threads before_loader={thr0} after_vkCreateDevice={thr2}");
        Console.WriteLine($"modules_added_by_loader_and_driver={names.Count} [{string.Join(",", names)}]");
        return 0;
    }
}
