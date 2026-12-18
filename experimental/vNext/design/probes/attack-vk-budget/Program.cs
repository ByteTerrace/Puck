using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

unsafe class Program
{
    static delegate* unmanaged[Stdcall]<nint, byte*, nint> vkGetInstanceProcAddr;
    static delegate* unmanaged[Stdcall]<nint, byte*, nint> vkGetDeviceProcAddr;
    static readonly List<string> ValidationMessages = [];

    static int Main()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException();

        var proc = Process.GetCurrentProcess();
        void LogMem(string label)
        {
            proc.Refresh();
            Console.WriteLine($"[MEM] {label,-34} Private={proc.PrivateMemorySize64 / (1024.0 * 1024.0):F2} MiB  WorkingSet={proc.WorkingSet64 / (1024.0 * 1024.0):F2} MiB");
        }

        LogMem("Before loading vulkan-1.dll");
        nint vkLib = NativeLibrary.Load(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll"));
        vkGetInstanceProcAddr = (delegate* unmanaged[Stdcall]<nint, byte*, nint>)NativeLibrary.GetExport(vkLib, "vkGetInstanceProcAddr");
        vkGetDeviceProcAddr = (delegate* unmanaged[Stdcall]<nint, byte*, nint>)NativeLibrary.GetExport(vkLib, "vkGetDeviceProcAddr");

        // 1. Audit extensions across all physical devices + test core.md §8 minimal instance extension list under validation
        RunValidationAndDeviceAudit();
        Console.WriteLine();

        // 2. Valid Vulkan 1.3 instance + device on RTX 4070 + memory requirements + SPIR-V 1.5 + pipeline timings
        RunValidBudgetAndShaderProbe(LogMem);

        NativeLibrary.Free(vkLib);
        return 0;
    }

    static nint GetInstProc(nint instance, string name)
    {
        byte[] utf8 = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = utf8) return vkGetInstanceProcAddr(instance, p);
    }

    static nint GetDevProc(nint device, string name)
    {
        byte[] utf8 = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = utf8) return vkGetDeviceProcAddr(device, p);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static uint DebugCallback(uint severity, uint type, VkDebugUtilsMessengerCallbackDataEXT* data, void* userData)
    {
        string id = data->pMessageIdName != null ? Marshal.PtrToStringAnsi((nint)data->pMessageIdName) ?? "" : "";
        string msg = data->pMessage != null ? Marshal.PtrToStringAnsi((nint)data->pMessage) ?? "" : "";
        ValidationMessages.Add($"[{id}] {msg}");
        return 0;
    }

    static void RunValidationAndDeviceAudit()
    {
        Console.WriteLine("=== 1. EXTENSION AUDIT & CORE.MD §8 VALIDATION CHECK ===");
        var vkCreateInstance = (delegate* unmanaged[Stdcall]<VkInstanceCreateInfo*, void*, nint*, int>)GetInstProc(0, "vkCreateInstance");

        byte* appName = (byte*)Marshal.StringToHGlobalAnsi("attack-vk-budget");
        byte* layerVal = (byte*)Marshal.StringToHGlobalAnsi("VK_LAYER_KHRONOS_validation");
        byte* extSurf = (byte*)Marshal.StringToHGlobalAnsi("VK_KHR_surface");
        byte* extWin = (byte*)Marshal.StringToHGlobalAnsi("VK_KHR_win32_surface");
        byte* extDbg = (byte*)Marshal.StringToHGlobalAnsi("VK_EXT_debug_utils");
        byte* extSwapMaint = (byte*)Marshal.StringToHGlobalAnsi("VK_EXT_swapchain_maintenance1");
        byte* extSwap = (byte*)Marshal.StringToHGlobalAnsi("VK_KHR_swapchain");

        byte** layers = stackalloc byte*[1];
        layers[0] = layerVal;
        byte** instExts = stackalloc byte*[3];
        instExts[0] = extSurf;
        instExts[1] = extWin;
        instExts[2] = extDbg;

        var appInfo = new VkApplicationInfo
        {
            sType = 0,
            pApplicationName = appName,
            pEngineName = appName,
            apiVersion = (1u << 22) | (3u << 12)
        };
        var dbgInfo = new VkDebugUtilsMessengerCreateInfoEXT
        {
            sType = 1000128004,
            messageSeverity = 0x1000 | 0x0100, // error | warning
            messageType = 0x1 | 0x2,          // general | validation
            pfnUserCallback = (nint)(delegate* unmanaged[Stdcall]<uint, uint, VkDebugUtilsMessengerCallbackDataEXT*, void*, uint>)&DebugCallback
        };
        var ici = new VkInstanceCreateInfo
        {
            sType = 1,
            pNext = &dbgInfo,
            pApplicationInfo = &appInfo,
            enabledLayerCount = 1,
            ppEnabledLayerNames = layers,
            enabledExtensionCount = 3,
            ppEnabledExtensionNames = instExts
        };

        nint instance = 0;
        int rc = vkCreateInstance(&ici, null, &instance);
        Console.WriteLine($"vkCreateInstance(core.md §8 extensions + validation + debug_utils) = {rc}");
        if (rc != 0) throw new Exception($"vkCreateInstance failed: {rc}");

        var vkDestroyInstance = (delegate* unmanaged[Stdcall]<nint, void*, void>)GetInstProc(instance, "vkDestroyInstance");
        var vkCreateDbg = (delegate* unmanaged[Stdcall]<nint, VkDebugUtilsMessengerCreateInfoEXT*, void*, ulong*, int>)GetInstProc(instance, "vkCreateDebugUtilsMessengerEXT");
        var vkDestroyDbg = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetInstProc(instance, "vkDestroyDebugUtilsMessengerEXT");
        ulong dbgMessenger = 0;
        if (vkCreateDbg != null) vkCreateDbg(instance, &dbgInfo, null, &dbgMessenger);
        var vkEnumPhys = (delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)GetInstProc(instance, "vkEnumeratePhysicalDevices");
        var vkGetProps = (delegate* unmanaged[Stdcall]<nint, VkPhysicalDeviceProperties*, void>)GetInstProc(instance, "vkGetPhysicalDeviceProperties");
        var vkEnumDevExt = (delegate* unmanaged[Stdcall]<nint, byte*, uint*, VkExtensionProperties*, int>)GetInstProc(instance, "vkEnumerateDeviceExtensionProperties");
        var vkCreateDevice = (delegate* unmanaged[Stdcall]<nint, VkDeviceCreateInfo*, void*, nint*, int>)GetInstProc(instance, "vkCreateDevice");
        var vkDestroyDevice = (delegate* unmanaged[Stdcall]<nint, void*, void>)GetInstProc(instance, "vkDestroyDevice");

        uint gpuCount = 0;
        vkEnumPhys(instance, &gpuCount, null);
        nint* gpus = stackalloc nint[(int)gpuCount];
        vkEnumPhys(instance, &gpuCount, gpus);

        nint rtx4070 = 0;
        for (int i = 0; i < gpuCount; i++)
        {
            VkPhysicalDeviceProperties props;
            vkGetProps(gpus[i], &props);
            string name = Marshal.PtrToStringAnsi((nint)props.deviceName) ?? "";
            uint extCount = 0;
            vkEnumDevExt(gpus[i], null, &extCount, null);
            var exts = new VkExtensionProperties[extCount];
            bool hasExtMaint1 = false, hasKhrMaint1 = false, hasSwapchain = false;
            fixed (VkExtensionProperties* pExts = exts)
            {
                vkEnumDevExt(gpus[i], null, &extCount, pExts);
                for (int j = 0; j < extCount; j++)
                {
                    string en = Marshal.PtrToStringAnsi((nint)pExts[j].extensionName) ?? "";
                    if (en == "VK_EXT_swapchain_maintenance1") hasExtMaint1 = true;
                    if (en == "VK_KHR_swapchain_maintenance1") hasKhrMaint1 = true;
                    if (en == "VK_KHR_swapchain") hasSwapchain = true;
                }
            }
            Console.WriteLine($"GPU{i}: '{name}' api={props.apiVersion >> 22}.{(props.apiVersion >> 12) & 0x3FF}.{props.apiVersion & 0xFFF} swapchain={hasSwapchain} EXT_swapchain_maintenance1={hasExtMaint1} KHR_swapchain_maintenance1={hasKhrMaint1} bufferImageGranularity={props.limits.bufferImageGranularity}");
            if (name.Contains("4070")) rtx4070 = gpus[i];
        }

        // Attempt vkCreateDevice on RTX 4070 enabling VK_EXT_swapchain_maintenance1 WITHOUT VK_KHR_get_surface_capabilities2 / VK_EXT_surface_maintenance1
        ValidationMessages.Clear();
        float prio = 1.0f;
        var qci = new VkDeviceQueueCreateInfo { sType = 2, queueFamilyIndex = 0, queueCount = 1, pQueuePriorities = &prio };
        byte** devExts = stackalloc byte*[2];
        devExts[0] = extSwap;
        devExts[1] = extSwapMaint;
        var dci = new VkDeviceCreateInfo
        {
            sType = 3,
            queueCreateInfoCount = 1,
            pQueueCreateInfos = &qci,
            enabledExtensionCount = 2,
            ppEnabledExtensionNames = devExts
        };
        nint badDev = 0;
        int drc = vkCreateDevice(rtx4070, &dci, null, &badDev);
        Console.WriteLine($"vkCreateDevice(with core.md §8 instance extensions + VK_EXT_swapchain_maintenance1) = {drc}");
        Console.WriteLine($"Validation messages captured: {ValidationMessages.Count}");
        foreach (string m in ValidationMessages)
            Console.WriteLine($"  VALIDATION: {m}");
        if (badDev != 0) vkDestroyDevice(badDev, null);

        if (dbgMessenger != 0 && vkDestroyDbg != null) vkDestroyDbg(instance, dbgMessenger, null);
        vkDestroyInstance(instance, null);
        Marshal.FreeHGlobal((nint)appName);
        Marshal.FreeHGlobal((nint)layerVal);
        Marshal.FreeHGlobal((nint)extSurf);
        Marshal.FreeHGlobal((nint)extWin);
        Marshal.FreeHGlobal((nint)extDbg);
        Marshal.FreeHGlobal((nint)extSwapMaint);
        Marshal.FreeHGlobal((nint)extSwap);
    }

    static void RunValidBudgetAndShaderProbe(Action<string> logMem)
    {
        Console.WriteLine("=== 2. VALID DEVICE, IMAGE/BUFFER MEMORY REQUIREMENTS, SPIR-V 1.5 & PIPELINE TIMING ===");
        var vkCreateInstance = (delegate* unmanaged[Stdcall]<VkInstanceCreateInfo*, void*, nint*, int>)GetInstProc(0, "vkCreateInstance");

        byte* appName = (byte*)Marshal.StringToHGlobalAnsi("attack-vk-valid");
        byte* extSurf = (byte*)Marshal.StringToHGlobalAnsi("VK_KHR_surface");
        byte* extWin = (byte*)Marshal.StringToHGlobalAnsi("VK_KHR_win32_surface");
        byte* extCaps2 = (byte*)Marshal.StringToHGlobalAnsi("VK_KHR_get_surface_capabilities2");
        byte* extSurfMaint = (byte*)Marshal.StringToHGlobalAnsi("VK_EXT_surface_maintenance1");
        byte* extSwap = (byte*)Marshal.StringToHGlobalAnsi("VK_KHR_swapchain");
        byte* extSwapMaint = (byte*)Marshal.StringToHGlobalAnsi("VK_EXT_swapchain_maintenance1");

        byte** instExts = stackalloc byte*[4];
        instExts[0] = extSurf;
        instExts[1] = extWin;
        instExts[2] = extCaps2;
        instExts[3] = extSurfMaint;

        var appInfo = new VkApplicationInfo { sType = 0, pApplicationName = appName, pEngineName = appName, apiVersion = (1u << 22) | (3u << 12) };
        var ici = new VkInstanceCreateInfo { sType = 1, pApplicationInfo = &appInfo, enabledExtensionCount = 4, ppEnabledExtensionNames = instExts };
        nint instance = 0;
        if (vkCreateInstance(&ici, null, &instance) != 0) throw new Exception("valid vkCreateInstance failed");
        logMem("After vkCreateInstance (no layers)");

        var vkDestroyInstance = (delegate* unmanaged[Stdcall]<nint, void*, void>)GetInstProc(instance, "vkDestroyInstance");
        var vkEnumPhys = (delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)GetInstProc(instance, "vkEnumeratePhysicalDevices");
        var vkGetProps = (delegate* unmanaged[Stdcall]<nint, VkPhysicalDeviceProperties*, void>)GetInstProc(instance, "vkGetPhysicalDeviceProperties");
        var vkCreateDevice = (delegate* unmanaged[Stdcall]<nint, VkDeviceCreateInfo*, void*, nint*, int>)GetInstProc(instance, "vkCreateDevice");

        uint gpuCount = 0;
        vkEnumPhys(instance, &gpuCount, null);
        nint* gpus = stackalloc nint[(int)gpuCount];
        vkEnumPhys(instance, &gpuCount, gpus);
        nint rtx4070 = 0;
        for (int i = 0; i < gpuCount; i++)
        {
            VkPhysicalDeviceProperties p;
            vkGetProps(gpus[i], &p);
            if ((Marshal.PtrToStringAnsi((nint)p.deviceName) ?? "").Contains("4070")) { rtx4070 = gpus[i]; break; }
        }

        float prio = 1.0f;
        var qci = new VkDeviceQueueCreateInfo { sType = 2, queueFamilyIndex = 0, queueCount = 1, pQueuePriorities = &prio };
        byte** devExts = stackalloc byte*[2];
        devExts[0] = extSwap;
        devExts[1] = extSwapMaint;
        var swMaintFeat = new VkPhysicalDeviceSwapchainMaintenance1FeaturesEXT { sType = 1000275000, swapchainMaintenance1 = 1 };
        var vk13Feat = new VkPhysicalDeviceVulkan13Features { sType = 53, pNext = &swMaintFeat, synchronization2 = 1, dynamicRendering = 1 };
        var dci = new VkDeviceCreateInfo { sType = 3, pNext = &vk13Feat, queueCreateInfoCount = 1, pQueueCreateInfos = &qci, enabledExtensionCount = 2, ppEnabledExtensionNames = devExts };
        nint device = 0;
        int drc = vkCreateDevice(rtx4070, &dci, null, &device);
        if (drc != 0) throw new Exception($"valid vkCreateDevice failed: {drc}");
        logMem("After vkCreateDevice (RTX 4070)");
        nint dev = device;

        var vkDestroyDevice = (delegate* unmanaged[Stdcall]<nint, void*, void>)GetDevProc(device, "vkDestroyDevice");
        var vkCreateImage = (delegate* unmanaged[Stdcall]<nint, VkImageCreateInfo*, void*, ulong*, int>)GetDevProc(device, "vkCreateImage");
        var vkDestroyImage = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetDevProc(device, "vkDestroyImage");
        var vkGetImgReq2 = (delegate* unmanaged[Stdcall]<nint, VkImageMemoryRequirementsInfo2*, VkMemoryRequirements2*, void>)GetDevProc(device, "vkGetImageMemoryRequirements2");
        var vkCreateBuffer = (delegate* unmanaged[Stdcall]<nint, VkBufferCreateInfo*, void*, ulong*, int>)GetDevProc(device, "vkCreateBuffer");
        var vkDestroyBuffer = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetDevProc(device, "vkDestroyBuffer");
        var vkGetBufReq = (delegate* unmanaged[Stdcall]<nint, ulong, VkMemoryRequirements*, void>)GetDevProc(device, "vkGetBufferMemoryRequirements");
        var vkCreateShader = (delegate* unmanaged[Stdcall]<nint, VkShaderModuleCreateInfo*, void*, ulong*, int>)GetDevProc(device, "vkCreateShaderModule");
        var vkDestroyShader = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetDevProc(device, "vkDestroyShaderModule");
        var vkCreateLayout = (delegate* unmanaged[Stdcall]<nint, VkPipelineLayoutCreateInfo*, void*, ulong*, int>)GetDevProc(device, "vkCreatePipelineLayout");
        var vkDestroyLayout = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetDevProc(device, "vkDestroyPipelineLayout");
        var vkCreateGfxPipelines = (delegate* unmanaged[Stdcall]<nint, ulong, uint, VkGraphicsPipelineCreateInfo*, void*, ulong*, int>)GetDevProc(device, "vkCreateGraphicsPipelines");
        var vkDestroyPipeline = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetDevProc(device, "vkDestroyPipeline");

        // Image 640x360 BGRA8_SRGB vs 3840x2160
        foreach (var (w, h) in new[] { (640u, 360u), (3840u, 2160u) })
        {
            var imgCi = new VkImageCreateInfo
            {
                sType = 14,
                imageType = 1, // 2D
                format = 50,   // VK_FORMAT_B8G8R8A8_SRGB
                width = w,
                height = h,
                depth = 1,
                mipLevels = 1,
                arrayLayers = 1,
                samples = 1,
                tiling = 0, // OPTIMAL
                usage = 0x10 // COLOR_ATTACHMENT_BIT
            };
            ulong img = 0;
            if (vkCreateImage(device, &imgCi, null, &img) != 0) throw new Exception("vkCreateImage");
            var ded = new VkMemoryDedicatedRequirements { sType = 1000127000 };
            var req2 = new VkMemoryRequirements2 { sType = 1000146003, pNext = &ded };
            var info2 = new VkImageMemoryRequirementsInfo2 { sType = 1000146001, image = img };
            vkGetImgReq2(device, &info2, &req2);
            ulong logical = (ulong)w * h * 4;
            Console.WriteLine($"Image {w}x{h} B8G8R8A8_SRGB: logical={logical} B, vkGetImageMemoryRequirements2 size={req2.size} B (+{req2.size - logical} B), align={req2.alignment} B, prefersDedicated={ded.prefersDedicatedAllocation}, requiresDedicated={ded.requiresDedicatedAllocation}");
            vkDestroyImage(device, img, null);
        }

        // 16-byte uniform buffer
        var bufCi = new VkBufferCreateInfo { sType = 12, size = 16, usage = 0x10 };
        ulong buf = 0;
        if (vkCreateBuffer(device, &bufCi, null, &buf) != 0) throw new Exception("vkCreateBuffer");
        VkMemoryRequirements bufReq;
        vkGetBufReq(device, buf, &bufReq);
        Console.WriteLine($"Buffer 16 B UBO: size={bufReq.size} B, alignment={bufReq.alignment} B");
        vkDestroyBuffer(device, buf, null);

        // Emit SPIR-V 1.5 shaders & validate with spirv-val
        string spvDir = AppContext.BaseDirectory;
        byte[] vertBytes = BuildVertexSpv(includePushConstantInInterface: true);
        byte[] vertBadBytes = BuildVertexSpv(includePushConstantInInterface: false);
        byte[] fragBytes = BuildFragmentSpv(0.9f);
        string vertPath = Path.Combine(spvDir, "vert.spv");
        string vertBadPath = Path.Combine(spvDir, "vert_no_pc_iface.spv");
        string fragPath = Path.Combine(spvDir, "frag.spv");
        File.WriteAllBytes(vertPath, vertBytes);
        File.WriteAllBytes(vertBadPath, vertBadBytes);
        File.WriteAllBytes(fragPath, fragBytes);

        RunSpirvVal("vert.spv", vertPath);
        RunSpirvVal("vert_no_pc_iface.spv", vertBadPath);
        RunSpirvVal("frag.spv", fragPath);

        // Pipeline creation timing
        var pcRange = new VkPushConstantRange { stageFlags = 0x1, offset = 0, size = 16 };
        var plCi = new VkPipelineLayoutCreateInfo { sType = 30, pushConstantRangeCount = 1, pPushConstantRanges = &pcRange };
        ulong pipeLayout = 0;
        if (vkCreateLayout(device, &plCi, null, &pipeLayout) != 0) throw new Exception("vkCreatePipelineLayout");
        ulong layoutHandle = pipeLayout;

        byte* entryName = (byte*)Marshal.StringToHGlobalAnsi("main");

        double BuildPipelineOnce(float red, bool logFirst)
        {
            byte[] fBytes = BuildFragmentSpv(red);
            long t0 = Stopwatch.GetTimestamp();
            ulong vs = 0, fs = 0, pipe = 0;
            fixed (byte* pV = vertBytes, pF = fBytes)
            {
                var vsCi = new VkShaderModuleCreateInfo { sType = 16, codeSize = (nuint)vertBytes.Length, pCode = (uint*)pV };
                var fsCi = new VkShaderModuleCreateInfo { sType = 16, codeSize = (nuint)fBytes.Length, pCode = (uint*)pF };
                if (vkCreateShader(dev, &vsCi, null, &vs) != 0) throw new Exception("vs");
                if (vkCreateShader(dev, &fsCi, null, &fs) != 0) throw new Exception("fs");
            }
            var stages = stackalloc VkPipelineShaderStageCreateInfo[2];
            stages[0] = new VkPipelineShaderStageCreateInfo { sType = 18, stage = 0x1, module = vs, pName = entryName };
            stages[1] = new VkPipelineShaderStageCreateInfo { sType = 18, stage = 0x10, module = fs, pName = entryName };
            var vi = new VkPipelineVertexInputStateCreateInfo { sType = 19 };
            var ia = new VkPipelineInputAssemblyStateCreateInfo { sType = 20, topology = 3 }; // TRIANGLE_LIST
            var vp = new VkPipelineViewportStateCreateInfo { sType = 22, viewportCount = 1, scissorCount = 1 };
            var rs = new VkPipelineRasterizationStateCreateInfo { sType = 23, polygonMode = 0, cullMode = 0, frontFace = 0, lineWidth = 1.0f };
            var ms = new VkPipelineMultisampleStateCreateInfo { sType = 24, rasterizationSamples = 1 };
            var cbAtt = new VkPipelineColorBlendAttachmentState { colorWriteMask = 0xF };
            var cb = new VkPipelineColorBlendStateCreateInfo { sType = 26, attachmentCount = 1, pAttachments = &cbAtt };
            int* dyn = stackalloc int[2];
            dyn[0] = 0; dyn[1] = 1; // VIEWPORT, SCISSOR
            var ds = new VkPipelineDynamicStateCreateInfo { sType = 27, dynamicStateCount = 2, pDynamicStates = dyn };
            uint fmt = 50; // B8G8R8A8_SRGB
            var rend = new VkPipelineRenderingCreateInfo { sType = 1000044002, colorAttachmentCount = 1, pColorAttachmentFormats = &fmt };
            var gp = new VkGraphicsPipelineCreateInfo
            {
                sType = 28,
                pNext = &rend,
                stageCount = 2,
                pStages = stages,
                pVertexInputState = &vi,
                pInputAssemblyState = &ia,
                pViewportState = &vp,
                pRasterizationState = &rs,
                pMultisampleState = &ms,
                pColorBlendState = &cb,
                pDynamicState = &ds,
                layout = layoutHandle
            };
            int prc = vkCreateGfxPipelines(dev, 0, 1, &gp, null, &pipe);
            double msElapsed = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            if (prc != 0) throw new Exception($"vkCreateGraphicsPipelines={prc}");
            if (logFirst) logMem("After first vkCreateGraphicsPipelines");
            vkDestroyPipeline(dev, pipe, null);
            vkDestroyShader(dev, vs, null);
            vkDestroyShader(dev, fs, null);
            return msElapsed;
        }

        double coldMs = BuildPipelineOnce(0.9f, logFirst: true);
        double[] rebuilds = new double[21];
        for (int i = 0; i < rebuilds.Length; i++)
            rebuilds[i] = BuildPipelineOnce(0.01f * (i + 1), logFirst: false);
        Array.Sort(rebuilds);
        Console.WriteLine($"Pipeline cold={coldMs:F3} ms; 21 unique-red rebuilds min/median/max={rebuilds[0]:F3} / {rebuilds[10]:F3} / {rebuilds[20]:F3} ms");

        Marshal.FreeHGlobal((nint)entryName);
        vkDestroyLayout(device, pipeLayout, null);
        vkDestroyDevice(device, null);
        vkDestroyInstance(instance, null);

        Marshal.FreeHGlobal((nint)appName);
        Marshal.FreeHGlobal((nint)extSurf);
        Marshal.FreeHGlobal((nint)extWin);
        Marshal.FreeHGlobal((nint)extCaps2);
        Marshal.FreeHGlobal((nint)extSurfMaint);
        Marshal.FreeHGlobal((nint)extSwap);
        Marshal.FreeHGlobal((nint)extSwapMaint);
    }

    static void RunSpirvVal(string label, string path)
    {
        var psi = new ProcessStartInfo("spirv-val", $"--target-env vulkan1.3 \"{path}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using var p = Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Console.WriteLine($"spirv-val({label}) exit={p.ExitCode} {(string.IsNullOrWhiteSpace(stderr) ? "OK" : stderr.Trim())}");
    }

    static byte[] BuildVertexSpv(bool includePushConstantInInterface)
    {
        var w = new List<uint> { 0x07230203, 0x00010500, 0, 0, 0 };
        uint nextId = 1;
        uint Id() => nextId++;
        void Emit(ushort op, params uint[] ops) { w.Add(((uint)(ops.Length + 1) << 16) | op); w.AddRange(ops); }
        uint[] StrWords(string s)
        {
            byte[] utf = Encoding.UTF8.GetBytes(s + "\0");
            int n = (utf.Length + 3) / 4;
            uint[] res = new uint[n];
            for (int i = 0; i < utf.Length; i++) res[i / 4] |= (uint)utf[i] << ((i % 4) * 8);
            return res;
        }

        uint mainId = Id(), vIdx = Id(), glPos = Id(), pcVar = Id();
        uint voidT = Id(), fnT = Id(), boolT = Id(), intT = Id(), fltT = Id(), vec2T = Id(), vec4T = Id(), pcStructT = Id();
        uint ptrInInt = Id(), ptrOutVec4 = Id(), ptrPcStruct = Id(), ptrPcVec4 = Id();
        uint c0 = Id(), c1 = Id(), c0f = Id(), c1f = Id(), cNeg1f = Id();
        uint cV0x = Id(), cV0y = Id(), cV1x = Id(), cV1y = Id(), cV2x = Id(), cV2y = Id(), cV0 = Id(), cV1 = Id(), cV2 = Id();

        Emit(17, 1); // OpCapability Shader
        Emit(14, 0, 1); // OpMemoryModel Logical GLSL450
        var ep = new List<uint> { 0, mainId };
        ep.AddRange(StrWords("main"));
        ep.Add(vIdx); ep.Add(glPos);
        if (includePushConstantInInterface) ep.Add(pcVar);
        Emit(15, ep.ToArray()); // OpEntryPoint

        Emit(71, vIdx, 11, 42); // Decorate vIdx BuiltIn VertexIndex
        Emit(71, glPos, 11, 0); // Decorate glPos BuiltIn Position
        Emit(71, pcStructT, 2); // Decorate pcStructT Block
        Emit(72, pcStructT, 0, 35, 0); // MemberDecorate pcStructT 0 Offset 0

        Emit(19, voidT);
        Emit(33, fnT, voidT);
        Emit(20, boolT);
        Emit(21, intT, 32, 1);
        Emit(22, fltT, 32);
        Emit(23, vec2T, fltT, 2);
        Emit(23, vec4T, fltT, 4);
        Emit(30, pcStructT, vec4T);
        Emit(32, ptrInInt, 1, intT);
        Emit(32, ptrOutVec4, 3, vec4T);
        Emit(32, ptrPcStruct, 9, pcStructT);
        Emit(32, ptrPcVec4, 9, vec4T);

        Emit(43, intT, c0, 0);
        Emit(43, intT, c1, 1);
        uint F(float f) => BitConverter.SingleToUInt32Bits(f);
        Emit(43, fltT, c0f, F(0f));
        Emit(43, fltT, c1f, F(1f));
        Emit(43, fltT, cNeg1f, F(-1f));
        Emit(43, fltT, cV0x, F(-0.08f)); Emit(43, fltT, cV0y, F(0.08f));
        Emit(43, fltT, cV1x, F(0.08f));  Emit(43, fltT, cV1y, F(0.08f));
        Emit(43, fltT, cV2x, F(0.0f));   Emit(43, fltT, cV2y, F(-0.08f));
        Emit(44, vec2T, cV0, cV0x, cV0y);
        Emit(44, vec2T, cV1, cV1x, cV1y);
        Emit(44, vec2T, cV2, cV2x, cV2y);

        Emit(59, ptrInInt, vIdx, 1);
        Emit(59, ptrOutVec4, glPos, 3);
        Emit(59, ptrPcStruct, pcVar, 9);

        Emit(54, voidT, mainId, 0, fnT);
        Emit(248, Id());
        uint idx = Id(), eq0 = Id(), eq1 = Id(), p12 = Id(), p = Id();
        uint pcPtr = Id(), center = Id(), cx = Id(), cy = Id(), ncy = Id(), px = Id(), py = Id(), ox = Id(), oy = Id(), pos = Id();
        Emit(61, intT, idx, vIdx);
        Emit(170, boolT, eq0, idx, c0);
        Emit(170, boolT, eq1, idx, c1);
        Emit(169, vec2T, p12, eq1, cV1, cV2);
        Emit(169, vec2T, p, eq0, cV0, p12);
        Emit(65, ptrPcVec4, pcPtr, pcVar, c0);
        Emit(61, vec4T, center, pcPtr);
        Emit(81, fltT, cx, center, 0);
        Emit(81, fltT, cy, center, 1);
        Emit(133, fltT, ncy, cy, cNeg1f);
        Emit(81, fltT, px, p, 0);
        Emit(81, fltT, py, p, 1);
        Emit(129, fltT, ox, px, cx);
        Emit(129, fltT, oy, py, ncy);
        Emit(80, vec4T, pos, ox, oy, c0f, c1f);
        Emit(62, glPos, pos);
        Emit(253);
        Emit(56);

        w[3] = nextId;
        byte[] bytes = new byte[w.Count * 4];
        for (int i = 0; i < w.Count; i++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), w[i]);
        return bytes;
    }

    static byte[] BuildFragmentSpv(float red)
    {
        var w = new List<uint> { 0x07230203, 0x00010500, 0, 0, 0 };
        uint nextId = 1;
        uint Id() => nextId++;
        void Emit(ushort op, params uint[] ops) { w.Add(((uint)(ops.Length + 1) << 16) | op); w.AddRange(ops); }
        uint[] StrWords(string s)
        {
            byte[] utf = Encoding.UTF8.GetBytes(s + "\0");
            int n = (utf.Length + 3) / 4;
            uint[] res = new uint[n];
            for (int i = 0; i < utf.Length; i++) res[i / 4] |= (uint)utf[i] << ((i % 4) * 8);
            return res;
        }

        uint mainId = Id(), outColor = Id(), voidT = Id(), fnT = Id(), fltT = Id(), vec4T = Id(), ptrOutVec4 = Id();
        uint cR = Id(), cG = Id(), cB = Id(), cA = Id(), cCol = Id();

        Emit(17, 1);
        Emit(14, 0, 1);
        var ep = new List<uint> { 4, mainId };
        ep.AddRange(StrWords("main"));
        ep.Add(outColor);
        Emit(15, ep.ToArray());
        Emit(16, mainId, 7); // OriginUpperLeft
        Emit(71, outColor, 30, 0); // Location 0

        Emit(19, voidT);
        Emit(33, fnT, voidT);
        Emit(22, fltT, 32);
        Emit(23, vec4T, fltT, 4);
        Emit(32, ptrOutVec4, 3, vec4T);

        Emit(43, fltT, cR, BitConverter.SingleToUInt32Bits(red));
        Emit(43, fltT, cG, BitConverter.SingleToUInt32Bits(0.6f));
        Emit(43, fltT, cB, BitConverter.SingleToUInt32Bits(0.2f));
        Emit(43, fltT, cA, BitConverter.SingleToUInt32Bits(1.0f));
        Emit(44, vec4T, cCol, cR, cG, cB, cA);

        Emit(59, ptrOutVec4, outColor, 3);
        Emit(54, voidT, mainId, 0, fnT);
        Emit(248, Id());
        Emit(62, outColor, cCol);
        Emit(253);
        Emit(56);

        w[3] = nextId;
        byte[] bytes = new byte[w.Count * 4];
        for (int i = 0; i < w.Count; i++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), w[i]);
        return bytes;
    }

    [StructLayout(LayoutKind.Sequential)] struct VkApplicationInfo { public uint sType; public void* pNext; public byte* pApplicationName; public uint applicationVersion; public byte* pEngineName; public uint engineVersion; public uint apiVersion; }
    [StructLayout(LayoutKind.Sequential)] struct VkInstanceCreateInfo { public uint sType; public void* pNext; public uint flags; public VkApplicationInfo* pApplicationInfo; public uint enabledLayerCount; public byte** ppEnabledLayerNames; public uint enabledExtensionCount; public byte** ppEnabledExtensionNames; }
    [StructLayout(LayoutKind.Sequential)] struct VkDebugUtilsMessengerCreateInfoEXT { public uint sType; public void* pNext; public uint flags; public uint messageSeverity; public uint messageType; public nint pfnUserCallback; public void* pUserData; }
    [StructLayout(LayoutKind.Sequential)] struct VkDebugUtilsMessengerCallbackDataEXT { public uint sType; public void* pNext; public uint flags; public byte* pMessageIdName; public int messageIdNumber; public byte* pMessage; }
    [StructLayout(LayoutKind.Sequential)] struct VkExtensionProperties { public fixed byte extensionName[256]; public uint specVersion; }
    [StructLayout(LayoutKind.Sequential)] struct VkPhysicalDeviceLimits { public uint maxImageDimension1D, maxImageDimension2D, maxImageDimension3D, maxImageDimensionCube, maxImageArrayLayers, maxTexelBufferElements, maxUniformBufferRange, maxStorageBufferRange, maxPushConstantsSize, maxMemoryAllocationCount, maxSamplerAllocationCount; public ulong bufferImageGranularity, sparseAddressSpaceSize; public fixed byte rest[480]; }
    [StructLayout(LayoutKind.Sequential)] struct VkPhysicalDeviceProperties { public uint apiVersion, driverVersion, vendorID, deviceID, deviceType; public fixed byte deviceName[256]; public fixed byte pipelineCacheUUID[16]; public VkPhysicalDeviceLimits limits; public fixed byte sparseProps[64]; }
    [StructLayout(LayoutKind.Sequential)] struct VkDeviceQueueCreateInfo { public uint sType; public void* pNext; public uint flags; public uint queueFamilyIndex, queueCount; public float* pQueuePriorities; }
    [StructLayout(LayoutKind.Sequential)] struct VkDeviceCreateInfo { public uint sType; public void* pNext; public uint flags; public uint queueCreateInfoCount; public VkDeviceQueueCreateInfo* pQueueCreateInfos; public uint enabledLayerCount; public byte** ppEnabledLayerNames; public uint enabledExtensionCount; public byte** ppEnabledExtensionNames; public void* pEnabledFeatures; }
    [StructLayout(LayoutKind.Sequential)] struct VkPhysicalDeviceVulkan13Features { public uint sType; public void* pNext; public uint robustImageAccess, inlineUniformBlock, descriptorBindingInlineUniformBlockUpdateAfterBind, pipelineCreationCacheControl, privateData, shaderDemoteToHelperInvocation, shaderTerminateInvocation, subgroupSizeControl, computeFullSubgroups, synchronization2, textureCompressionASTC_HDR, shaderZeroInitializeWorkgroupMemory, dynamicRendering, shaderIntegerDotProduct, maintenance4; }
    [StructLayout(LayoutKind.Sequential)] struct VkPhysicalDeviceSwapchainMaintenance1FeaturesEXT { public uint sType; public void* pNext; public uint swapchainMaintenance1; }
    [StructLayout(LayoutKind.Sequential)] struct VkImageCreateInfo { public uint sType; public void* pNext; public uint flags, imageType, format, width, height, depth, mipLevels, arrayLayers, samples, tiling, usage, sharingMode, queueFamilyIndexCount; public uint* pQueueFamilyIndices; public uint initialLayout; }
    [StructLayout(LayoutKind.Sequential)] struct VkImageMemoryRequirementsInfo2 { public uint sType; public void* pNext; public ulong image; }
    [StructLayout(LayoutKind.Sequential)] struct VkMemoryRequirements2 { public uint sType; public void* pNext; public ulong size, alignment; public uint memoryTypeBits; }
    [StructLayout(LayoutKind.Sequential)] struct VkMemoryDedicatedRequirements { public uint sType; public void* pNext; public uint prefersDedicatedAllocation, requiresDedicatedAllocation; }
    [StructLayout(LayoutKind.Sequential)] struct VkBufferCreateInfo { public uint sType; public void* pNext; public uint flags; public ulong size; public uint usage, sharingMode, queueFamilyIndexCount; public uint* pQueueFamilyIndices; }
    [StructLayout(LayoutKind.Sequential)] struct VkMemoryRequirements { public ulong size, alignment; public uint memoryTypeBits; }
    [StructLayout(LayoutKind.Sequential)] struct VkShaderModuleCreateInfo { public uint sType; public void* pNext; public uint flags; public nuint codeSize; public uint* pCode; }
    [StructLayout(LayoutKind.Sequential)] struct VkPushConstantRange { public uint stageFlags, offset, size; }
    [StructLayout(LayoutKind.Sequential)] struct VkPipelineLayoutCreateInfo { public uint sType; public void* pNext; public uint flags, setLayoutCount; public ulong* pSetLayouts; public uint pushConstantRangeCount; public VkPushConstantRange* pPushConstantRanges; }
    [StructLayout(LayoutKind.Sequential)] struct VkPipelineShaderStageCreateInfo { public uint sType; public void* pNext; public uint flags, stage; public ulong module; public byte* pName; public void* pSpecializationInfo; }
    [StructLayout(LayoutKind.Sequential)] struct VkPipelineVertexInputStateCreateInfo { public uint sType; public void* pNext; public uint flags, vertexBindingDescriptionCount; public void* pVertexBindingDescriptions; public uint vertexAttributeDescriptionCount; public void* pVertexAttributeDescriptions; }
    [StructLayout(LayoutKind.Sequential)] struct VkPipelineInputAssemblyStateCreateInfo { public uint sType; public void* pNext; public uint flags, topology, primitiveRestartEnable; }
    [StructLayout(LayoutKind.Sequential)] struct VkPipelineViewportStateCreateInfo { public uint sType; public void* pNext; public uint flags, viewportCount; public void* pViewports; public uint scissorCount; public void* pScissors; }
    [StructLayout(LayoutKind.Sequential)] struct VkPipelineRasterizationStateCreateInfo { public uint sType; public void* pNext; public uint flags, depthClampEnable, rasterizerDiscardEnable, polygonMode, cullMode, frontFace, depthBiasEnable; public float depthBiasConstantFactor, depthBiasClamp, depthBiasSlopeFactor, lineWidth; }
    [StructLayout(LayoutKind.Sequential)] struct VkPipelineMultisampleStateCreateInfo { public uint sType; public void* pNext; public uint flags, rasterizationSamples, sampleShadingEnable; public float minSampleShading; public void* pSampleMask; public uint alphaToCoverageEnable, alphaToOneEnable; }
    [StructLayout(LayoutKind.Sequential)] struct VkPipelineColorBlendAttachmentState { public uint blendEnable, srcColorBlendFactor, dstColorBlendFactor, colorBlendOp, srcAlphaBlendFactor, dstAlphaBlendFactor, alphaBlendOp, colorWriteMask; }
    [StructLayout(LayoutKind.Sequential)] struct VkPipelineColorBlendStateCreateInfo { public uint sType; public void* pNext; public uint flags, logicOpEnable, logicOp, attachmentCount; public VkPipelineColorBlendAttachmentState* pAttachments; public fixed float blendConstants[4]; }
    [StructLayout(LayoutKind.Sequential)] struct VkPipelineDynamicStateCreateInfo { public uint sType; public void* pNext; public uint flags, dynamicStateCount; public int* pDynamicStates; }
    [StructLayout(LayoutKind.Sequential)] struct VkPipelineRenderingCreateInfo { public uint sType; public void* pNext; public uint viewMask, colorAttachmentCount; public uint* pColorAttachmentFormats; public uint depthAttachmentFormat, stencilAttachmentFormat; }
    [StructLayout(LayoutKind.Sequential)] struct VkGraphicsPipelineCreateInfo { public uint sType; public void* pNext; public uint flags, stageCount; public VkPipelineShaderStageCreateInfo* pStages; public VkPipelineVertexInputStateCreateInfo* pVertexInputState; public VkPipelineInputAssemblyStateCreateInfo* pInputAssemblyState; public void* pTessellationState; public VkPipelineViewportStateCreateInfo* pViewportState; public VkPipelineRasterizationStateCreateInfo* pRasterizationState; public VkPipelineMultisampleStateCreateInfo* pMultisampleState; public void* pDepthStencilState; public VkPipelineColorBlendStateCreateInfo* pColorBlendState; public VkPipelineDynamicStateCreateInfo* pDynamicState; public ulong layout; public ulong renderPass; public uint subpass; public ulong basePipelineHandle; public int basePipelineIndex; }
}
