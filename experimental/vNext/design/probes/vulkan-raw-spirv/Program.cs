using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using static VulkanRawSpirvProbe.Vk;

namespace VulkanRawSpirvProbe;

internal static unsafe class Program
{
    private static void Check(int res, string op)
    {
        if (res != 0) throw new InvalidOperationException($"{op} failed with VkResult={res}");
    }

    private static uint[] EmitSpirv16Compute()
    {
        var words = new List<uint>(128);
        uint nextId = 1;
        uint Id() => nextId++;

        void Inst(ushort opcode, params uint[] operands)
        {
            uint wc = (uint)(1 + operands.Length);
            words.Add((wc << 16) | opcode);
            words.AddRange(operands);
        }

        // Allocate IDs upfront
        uint idVoid = Id(), idFnVoid = Id(), idU32 = Id(), idBool = Id(), idV3U32 = Id();
        uint idPtrInV3 = Id(), idPtrInU32 = Id(), idRtArr = Id(), idOutBuf = Id();
        uint idPtrSbOutBuf = Id(), idPtrSbU32 = Id();
        uint idC0 = Id(), idC3 = Id(), idC7 = Id(), idC64 = Id();
        uint idGlId = Id(), idVarOut = Id();
        uint idMain = Id(), idEntry = Id(), idPtrX = Id(), idValId = Id(), idCond = Id();
        uint idThen = Id(), idMul = Id(), idVal = Id(), idPtrElem = Id(), idMerge = Id();

        // Header placeholder (5 words)
        words.Add(0x07230203); // Magic
        words.Add(0x00010600); // SPIR-V 1.6
        words.Add(0x00000000); // Generator
        words.Add(0);          // Bound (patched below)
        words.Add(0);          // Schema

        Inst(17, 1);           // OpCapability Shader
        Inst(14, 0, 1);        // OpMemoryModel Logical GLSL450
        Inst(15, 5, idMain, 0x6E69616Du, 0x00000000u, idGlId); // OpEntryPoint GLCompute %main "main" %gl_GlobalInvocationID
        Inst(16, idMain, 17, 64, 1, 1); // OpExecutionMode %main LocalSize 64 1 1

        // Decorations
        Inst(71, idGlId, 11, 28);   // OpDecorate %gl_GlobalInvocationID BuiltIn GlobalInvocationId
        Inst(71, idRtArr, 6, 4);    // OpDecorate %rtarray_u32 ArrayStride 4
        Inst(71, idOutBuf, 2);      // OpDecorate %OutBuf Block
        Inst(72, idOutBuf, 0, 35, 0); // OpMemberDecorate %OutBuf 0 Offset 0
        Inst(71, idVarOut, 34, 0);  // OpDecorate %var_out DescriptorSet 0
        Inst(71, idVarOut, 33, 0);  // OpDecorate %var_out Binding 0

        // Types
        Inst(19, idVoid);
        Inst(33, idFnVoid, idVoid);
        Inst(21, idU32, 32, 0);
        Inst(20, idBool);
        Inst(23, idV3U32, idU32, 3);
        Inst(32, idPtrInV3, 1, idV3U32);
        Inst(32, idPtrInU32, 1, idU32);
        Inst(29, idRtArr, idU32);
        Inst(30, idOutBuf, idRtArr);
        Inst(32, idPtrSbOutBuf, 12, idOutBuf);
        Inst(32, idPtrSbU32, 12, idU32);

        // Constants & Variables
        Inst(43, idU32, idC0, 0);
        Inst(43, idU32, idC3, 3);
        Inst(43, idU32, idC7, 7);
        Inst(43, idU32, idC64, 64);
        Inst(59, idPtrInV3, idGlId, 1);     // Input
        Inst(59, idPtrSbOutBuf, idVarOut, 12); // StorageBuffer

        // Function %main
        Inst(54, idVoid, idMain, 0, idFnVoid);
        Inst(248, idEntry);
        Inst(65, idPtrInU32, idPtrX, idGlId, idC0);
        Inst(61, idU32, idValId, idPtrX);
        Inst(176, idBool, idCond, idValId, idC64);
        Inst(247, idMerge, 0);
        Inst(250, idCond, idThen, idMerge);
        Inst(248, idThen);
        Inst(132, idU32, idMul, idValId, idC3);
        Inst(128, idU32, idVal, idMul, idC7);
        Inst(65, idPtrSbU32, idPtrElem, idVarOut, idC0, idValId);
        Inst(62, idPtrElem, idVal);
        Inst(249, idMerge);
        Inst(248, idMerge);
        Inst(253);
        Inst(56);

        words[3] = nextId;
        return words.ToArray();
    }

    private static nint GetProc(delegate* unmanaged[Stdcall]<nint, byte*, nint> getProc, nint handle, string name)
    {
        byte[] utf8 = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = utf8)
        {
            nint fn = getProc(handle, p);
            if (fn == 0) throw new MissingMethodException($"Missing Vulkan proc: {name}");
            return fn;
        }
    }

    public static int Main()
    {
        nint vkLib = NativeLibrary.Load("vulkan-1.dll");
        var vkGetInstanceProcAddr = (delegate* unmanaged[Stdcall]<nint, byte*, nint>)NativeLibrary.GetExport(vkLib, "vkGetInstanceProcAddr");

        byte[] sCreateInstance = "vkCreateInstance\0"u8.ToArray();
        nint pCreateInst;
        fixed (byte* p = sCreateInstance) pCreateInst = vkGetInstanceProcAddr(0, p);
        var vkCreateInstance = (delegate* unmanaged[Stdcall]<VkInstanceCreateInfo*, void*, nint*, int>)pCreateInst;

        long tInit0 = Stopwatch.GetTimestamp();
        byte[] appName = "puck-probe\0"u8.ToArray();
        byte[] entryName = "main\0"u8.ToArray();
        nint instance = 0;
        fixed (byte* pApp = appName)
        {
            var appInfo = new VkApplicationInfo
            {
                sType = VK_STRUCTURE_TYPE_APPLICATION_INFO,
                pApplicationName = pApp,
                applicationVersion = 1,
                pEngineName = pApp,
                engineVersion = 1,
                apiVersion = VK_API_VERSION_1_3,
            };
            var ici = new VkInstanceCreateInfo
            {
                sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO,
                pApplicationInfo = &appInfo,
            };
            Check(vkCreateInstance(&ici, null, &instance), "vkCreateInstance");
        }

        var vkDestroyInstance = (delegate* unmanaged[Stdcall]<nint, void*, void>)GetProc(vkGetInstanceProcAddr, instance, "vkDestroyInstance");
        var vkEnumeratePhysicalDevices = (delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)GetProc(vkGetInstanceProcAddr, instance, "vkEnumeratePhysicalDevices");
        var vkGetPhysicalDeviceProperties = (delegate* unmanaged[Stdcall]<nint, VkPhysicalDeviceProperties*, void>)GetProc(vkGetInstanceProcAddr, instance, "vkGetPhysicalDeviceProperties");
        var vkGetPhysicalDeviceQueueFamilyProperties = (delegate* unmanaged[Stdcall]<nint, uint*, VkQueueFamilyProperties*, void>)GetProc(vkGetInstanceProcAddr, instance, "vkGetPhysicalDeviceQueueFamilyProperties");
        var vkGetPhysicalDeviceMemoryProperties = (delegate* unmanaged[Stdcall]<nint, VkPhysicalDeviceMemoryProperties*, void>)GetProc(vkGetInstanceProcAddr, instance, "vkGetPhysicalDeviceMemoryProperties");
        var vkCreateDevice = (delegate* unmanaged[Stdcall]<nint, VkDeviceCreateInfo*, void*, nint*, int>)GetProc(vkGetInstanceProcAddr, instance, "vkCreateDevice");
        var vkGetDeviceProcAddr = (delegate* unmanaged[Stdcall]<nint, byte*, nint>)GetProc(vkGetInstanceProcAddr, instance, "vkGetDeviceProcAddr");

        uint gpuCount = 0;
        Check(vkEnumeratePhysicalDevices(instance, &gpuCount, null), "vkEnumeratePhysicalDevices(count)");
        if (gpuCount == 0) throw new InvalidOperationException("No Vulkan physical devices found");
        nint[] gpus = new nint[gpuCount];
        fixed (nint* pGpus = gpus) Check(vkEnumeratePhysicalDevices(instance, &gpuCount, pGpus), "vkEnumeratePhysicalDevices");

        nint phys = gpus[0];
        VkPhysicalDeviceProperties props;
        vkGetPhysicalDeviceProperties(phys, &props);
        for (uint i = 0; i < gpuCount; i++)
        {
            VkPhysicalDeviceProperties p;
            vkGetPhysicalDeviceProperties(gpus[i], &p);
            if (p.deviceType == 2) { phys = gpus[i]; props = p; break; } // Discrete GPU
        }
        string devName = Marshal.PtrToStringUTF8((nint)props.deviceName) ?? "unknown";

        uint qfCount = 0;
        vkGetPhysicalDeviceQueueFamilyProperties(phys, &qfCount, null);
        var qfs = new VkQueueFamilyProperties[qfCount];
        fixed (VkQueueFamilyProperties* pQfs = qfs) vkGetPhysicalDeviceQueueFamilyProperties(phys, &qfCount, pQfs);
        uint computeQf = uint.MaxValue;
        for (uint i = 0; i < qfCount; i++)
        {
            if ((qfs[i].queueFlags & VK_QUEUE_COMPUTE_BIT) != 0) { computeQf = i; break; }
        }
        if (computeQf == uint.MaxValue) throw new InvalidOperationException("No compute queue family");

        float qPrio = 1.0f;
        var tlFeat = new VkPhysicalDeviceTimelineSemaphoreFeatures
        {
            sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_TIMELINE_SEMAPHORE_FEATURES,
            timelineSemaphore = 1,
        };
        var qci = new VkDeviceQueueCreateInfo
        {
            sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO,
            queueFamilyIndex = computeQf,
            queueCount = 1,
            pQueuePriorities = &qPrio,
        };
        var dci = new VkDeviceCreateInfo
        {
            sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO,
            pNext = &tlFeat,
            queueCreateInfoCount = 1,
            pQueueCreateInfos = &qci,
        };
        nint dev = 0;
        Check(vkCreateDevice(phys, &dci, null, &dev), "vkCreateDevice");
        long tInit1 = Stopwatch.GetTimestamp();
        double initMs = (tInit1 - tInit0) * 1000.0 / Stopwatch.Frequency;

        var vkDestroyDevice = (delegate* unmanaged[Stdcall]<nint, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkDestroyDevice");
        var vkGetDeviceQueue = (delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkGetDeviceQueue");
        var vkCreateShaderModule = (delegate* unmanaged[Stdcall]<nint, VkShaderModuleCreateInfo*, void*, ulong*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkCreateShaderModule");
        var vkDestroyShaderModule = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkDestroyShaderModule");
        var vkCreateDescriptorSetLayout = (delegate* unmanaged[Stdcall]<nint, VkDescriptorSetLayoutCreateInfo*, void*, ulong*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkCreateDescriptorSetLayout");
        var vkDestroyDescriptorSetLayout = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkDestroyDescriptorSetLayout");
        var vkCreatePipelineLayout = (delegate* unmanaged[Stdcall]<nint, VkPipelineLayoutCreateInfo*, void*, ulong*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkCreatePipelineLayout");
        var vkDestroyPipelineLayout = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkDestroyPipelineLayout");
        var vkCreatePipelineCache = (delegate* unmanaged[Stdcall]<nint, VkPipelineCacheCreateInfo*, void*, ulong*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkCreatePipelineCache");
        var vkDestroyPipelineCache = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkDestroyPipelineCache");
        var vkCreateComputePipelines = (delegate* unmanaged[Stdcall]<nint, ulong, uint, VkComputePipelineCreateInfo*, void*, ulong*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkCreateComputePipelines");
        var vkDestroyPipeline = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkDestroyPipeline");
        var vkCreateBuffer = (delegate* unmanaged[Stdcall]<nint, VkBufferCreateInfo*, void*, ulong*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkCreateBuffer");
        var vkDestroyBuffer = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkDestroyBuffer");
        var vkGetBufferMemoryRequirements = (delegate* unmanaged[Stdcall]<nint, ulong, VkMemoryRequirements*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkGetBufferMemoryRequirements");
        var vkAllocateMemory = (delegate* unmanaged[Stdcall]<nint, VkMemoryAllocateInfo*, void*, ulong*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkAllocateMemory");
        var vkFreeMemory = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkFreeMemory");
        var vkBindBufferMemory = (delegate* unmanaged[Stdcall]<nint, ulong, ulong, ulong, int>)GetProc(vkGetDeviceProcAddr, dev, "vkBindBufferMemory");
        var vkMapMemory = (delegate* unmanaged[Stdcall]<nint, ulong, ulong, ulong, uint, void**, int>)GetProc(vkGetDeviceProcAddr, dev, "vkMapMemory");
        var vkUnmapMemory = (delegate* unmanaged[Stdcall]<nint, ulong, void>)GetProc(vkGetDeviceProcAddr, dev, "vkUnmapMemory");
        var vkCreateDescriptorPool = (delegate* unmanaged[Stdcall]<nint, VkDescriptorPoolCreateInfo*, void*, ulong*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkCreateDescriptorPool");
        var vkDestroyDescriptorPool = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkDestroyDescriptorPool");
        var vkAllocateDescriptorSets = (delegate* unmanaged[Stdcall]<nint, VkDescriptorSetAllocateInfo*, ulong*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkAllocateDescriptorSets");
        var vkUpdateDescriptorSets = (delegate* unmanaged[Stdcall]<nint, uint, VkWriteDescriptorSet*, uint, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkUpdateDescriptorSets");
        var vkCreateCommandPool = (delegate* unmanaged[Stdcall]<nint, VkCommandPoolCreateInfo*, void*, ulong*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkCreateCommandPool");
        var vkDestroyCommandPool = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkDestroyCommandPool");
        var vkAllocateCommandBuffers = (delegate* unmanaged[Stdcall]<nint, VkCommandBufferAllocateInfo*, nint*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkAllocateCommandBuffers");
        var vkBeginCommandBuffer = (delegate* unmanaged[Stdcall]<nint, VkCommandBufferBeginInfo*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkBeginCommandBuffer");
        var vkEndCommandBuffer = (delegate* unmanaged[Stdcall]<nint, int>)GetProc(vkGetDeviceProcAddr, dev, "vkEndCommandBuffer");
        var vkCmdBindPipeline = (delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)GetProc(vkGetDeviceProcAddr, dev, "vkCmdBindPipeline");
        var vkCmdBindDescriptorSets = (delegate* unmanaged[Stdcall]<nint, uint, ulong, uint, uint, ulong*, uint, uint*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkCmdBindDescriptorSets");
        var vkCmdDispatch = (delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)GetProc(vkGetDeviceProcAddr, dev, "vkCmdDispatch");
        var vkCreateSemaphore = (delegate* unmanaged[Stdcall]<nint, VkSemaphoreCreateInfo*, void*, ulong*, int>)GetProc(vkGetDeviceProcAddr, dev, "vkCreateSemaphore");
        var vkDestroySemaphore = (delegate* unmanaged[Stdcall]<nint, ulong, void*, void>)GetProc(vkGetDeviceProcAddr, dev, "vkDestroySemaphore");
        var vkQueueSubmit = (delegate* unmanaged[Stdcall]<nint, uint, VkSubmitInfo*, ulong, int>)GetProc(vkGetDeviceProcAddr, dev, "vkQueueSubmit");
        var vkWaitSemaphores = (delegate* unmanaged[Stdcall]<nint, VkSemaphoreWaitInfo*, ulong, int>)GetProc(vkGetDeviceProcAddr, dev, "vkWaitSemaphores");
        var vkDeviceWaitIdle = (delegate* unmanaged[Stdcall]<nint, int>)GetProc(vkGetDeviceProcAddr, dev, "vkDeviceWaitIdle");

        nint queue = 0;
        vkGetDeviceQueue(dev, computeQf, 0, &queue);

        uint[] spirv = EmitSpirv16Compute();

        var dslBind = new VkDescriptorSetLayoutBinding
        {
            binding = 0,
            descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
            descriptorCount = 1,
            stageFlags = VK_SHADER_STAGE_COMPUTE_BIT,
        };
        var dslCi = new VkDescriptorSetLayoutCreateInfo
        {
            sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO,
            bindingCount = 1,
            pBindings = &dslBind,
        };
        ulong dsl = 0;
        Check(vkCreateDescriptorSetLayout(dev, &dslCi, null, &dsl), "vkCreateDescriptorSetLayout");

        var plCi = new VkPipelineLayoutCreateInfo
        {
            sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO,
            setLayoutCount = 1,
            pSetLayouts = &dsl,
        };
        ulong pipeLayout = 0;
        Check(vkCreatePipelineLayout(dev, &plCi, null, &pipeLayout), "vkCreatePipelineLayout");

        var pccInfo = new VkPipelineCacheCreateInfo { sType = VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO };
        ulong pipeCache = 0;
        Check(vkCreatePipelineCache(dev, &pccInfo, null, &pipeCache), "vkCreatePipelineCache");

        // Measure ShaderModule + ComputePipeline (cold no cache, then warm with cache)
        double[] coldPipeUs = new double[5];
        double[] warmPipeUs = new double[5];
        ulong finalPipe = 0;
        fixed (uint* pSpv = spirv)
        fixed (byte* pEntry = entryName)
        {
            for (int i = 0; i < 5; i++)
            {
                long s0 = Stopwatch.GetTimestamp();
                var smCi = new VkShaderModuleCreateInfo
                {
                    sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO,
                    codeSize = (nuint)(spirv.Length * 4),
                    pCode = pSpv,
                };
                ulong sm = 0;
                Check(vkCreateShaderModule(dev, &smCi, null, &sm), "vkCreateShaderModule");
                var cpCi = new VkComputePipelineCreateInfo
                {
                    sType = VK_STRUCTURE_TYPE_COMPUTE_PIPELINE_CREATE_INFO,
                    stage = new VkPipelineShaderStageCreateInfo
                    {
                        sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
                        stage = VK_SHADER_STAGE_COMPUTE_BIT,
                        module = sm,
                        pName = pEntry,
                    },
                    layout = pipeLayout,
                };
                ulong pCold = 0;
                Check(vkCreateComputePipelines(dev, 0, 1, &cpCi, null, &pCold), "vkCreateComputePipelines(cold)");
                long s1 = Stopwatch.GetTimestamp();
                coldPipeUs[i] = (s1 - s0) * 1_000_000.0 / Stopwatch.Frequency;
                vkDestroyPipeline(dev, pCold, null);
                vkDestroyShaderModule(dev, sm, null);
            }

            // Warm with VkPipelineCache
            for (int i = 0; i < 6; i++)
            {
                long s0 = Stopwatch.GetTimestamp();
                var smCi = new VkShaderModuleCreateInfo
                {
                    sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO,
                    codeSize = (nuint)(spirv.Length * 4),
                    pCode = pSpv,
                };
                ulong sm = 0;
                Check(vkCreateShaderModule(dev, &smCi, null, &sm), "vkCreateShaderModule");
                var cpCi = new VkComputePipelineCreateInfo
                {
                    sType = VK_STRUCTURE_TYPE_COMPUTE_PIPELINE_CREATE_INFO,
                    stage = new VkPipelineShaderStageCreateInfo
                    {
                        sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
                        stage = VK_SHADER_STAGE_COMPUTE_BIT,
                        module = sm,
                        pName = pEntry,
                    },
                    layout = pipeLayout,
                };
                ulong pWarm = 0;
                Check(vkCreateComputePipelines(dev, pipeCache, 1, &cpCi, null, &pWarm), "vkCreateComputePipelines(warm)");
                long s1 = Stopwatch.GetTimestamp();
                if (i > 0) warmPipeUs[i - 1] = (s1 - s0) * 1_000_000.0 / Stopwatch.Frequency;
                if (i == 5) finalPipe = pWarm;
                else vkDestroyPipeline(dev, pWarm, null);
                vkDestroyShaderModule(dev, sm, null);
            }
        }

        // Create storage buffer (64 uints = 256 bytes)
        var bCi = new VkBufferCreateInfo
        {
            sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO,
            size = 256,
            usage = VK_BUFFER_USAGE_STORAGE_BUFFER_BIT,
        };
        ulong buffer = 0;
        Check(vkCreateBuffer(dev, &bCi, null, &buffer), "vkCreateBuffer");
        VkMemoryRequirements memReq;
        vkGetBufferMemoryRequirements(dev, buffer, &memReq);

        VkPhysicalDeviceMemoryProperties memProps;
        vkGetPhysicalDeviceMemoryProperties(phys, &memProps);
        uint memTypeIdx = uint.MaxValue;
        uint wantFlags = VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT;
        var types = (VkMemoryType*)memProps.memoryTypes;
        for (uint i = 0; i < memProps.memoryTypeCount; i++)
        {
            if (((memReq.memoryTypeBits & (1u << (int)i)) != 0) && ((types[i].propertyFlags & wantFlags) == wantFlags))
            {
                memTypeIdx = i;
                break;
            }
        }
        if (memTypeIdx == uint.MaxValue)
        {
            var sb = new StringBuilder($"No host-visible coherent memory type: bits=0x{memReq.memoryTypeBits:X} count={memProps.memoryTypeCount}");
            for (uint i = 0; i < Math.Min(memProps.memoryTypeCount, 32u); i++)
                sb.Append($" [{i}:flags=0x{types[i].propertyFlags:X},heap={types[i].heapIndex}]");
            throw new InvalidOperationException(sb.ToString());
        }

        var allocInfo = new VkMemoryAllocateInfo
        {
            sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
            allocationSize = memReq.size,
            memoryTypeIndex = memTypeIdx,
        };
        ulong mem = 0;
        Check(vkAllocateMemory(dev, &allocInfo, null, &mem), "vkAllocateMemory");
        Check(vkBindBufferMemory(dev, buffer, mem, 0), "vkBindBufferMemory");

        var dpSize = new VkDescriptorPoolSize { type = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, descriptorCount = 1 };
        var dpCi = new VkDescriptorPoolCreateInfo
        {
            sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO,
            maxSets = 1,
            poolSizeCount = 1,
            pPoolSizes = &dpSize,
        };
        ulong dPool = 0;
        Check(vkCreateDescriptorPool(dev, &dpCi, null, &dPool), "vkCreateDescriptorPool");
        var dsAi = new VkDescriptorSetAllocateInfo
        {
            sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO,
            descriptorPool = dPool,
            descriptorSetCount = 1,
            pSetLayouts = &dsl,
        };
        ulong dSet = 0;
        Check(vkAllocateDescriptorSets(dev, &dsAi, &dSet), "vkAllocateDescriptorSets");

        var dbInfo = new VkDescriptorBufferInfo { buffer = buffer, offset = 0, range = 256 };
        var wds = new VkWriteDescriptorSet
        {
            sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
            dstSet = dSet,
            dstBinding = 0,
            descriptorCount = 1,
            descriptorType = VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
            pBufferInfo = &dbInfo,
        };
        vkUpdateDescriptorSets(dev, 1, &wds, 0, null);

        var cpPoolCi = new VkCommandPoolCreateInfo
        {
            sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO,
            queueFamilyIndex = computeQf,
        };
        ulong cmdPool = 0;
        Check(vkCreateCommandPool(dev, &cpPoolCi, null, &cmdPool), "vkCreateCommandPool");
        var cbAi = new VkCommandBufferAllocateInfo
        {
            sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO,
            commandPool = cmdPool,
            level = 0,
            commandBufferCount = 1,
        };
        nint cmd = 0;
        Check(vkAllocateCommandBuffers(dev, &cbAi, &cmd), "vkAllocateCommandBuffers");

        var cbi = new VkCommandBufferBeginInfo
        {
            sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
            flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
        };
        Check(vkBeginCommandBuffer(cmd, &cbi), "vkBeginCommandBuffer");
        vkCmdBindPipeline(cmd, 1, finalPipe); // VK_PIPELINE_BIND_POINT_COMPUTE = 1
        vkCmdBindDescriptorSets(cmd, 1, pipeLayout, 0, 1, &dSet, 0, null);
        vkCmdDispatch(cmd, 1, 1, 1);
        Check(vkEndCommandBuffer(cmd), "vkEndCommandBuffer");

        var semType = new VkSemaphoreTypeCreateInfo
        {
            sType = VK_STRUCTURE_TYPE_SEMAPHORE_TYPE_CREATE_INFO,
            semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE,
            initialValue = 0,
        };
        var semCi = new VkSemaphoreCreateInfo
        {
            sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO,
            pNext = &semType,
        };
        ulong tlSem = 0;
        Check(vkCreateSemaphore(dev, &semCi, null, &tlSem), "vkCreateSemaphore");

        ulong sigVal = 1;
        var tlSub = new VkTimelineSemaphoreSubmitInfo
        {
            sType = VK_STRUCTURE_TYPE_TIMELINE_SEMAPHORE_SUBMIT_INFO,
            signalSemaphoreValueCount = 1,
            pSignalSemaphoreValues = &sigVal,
        };
        var sub = new VkSubmitInfo
        {
            sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
            pNext = &tlSub,
            commandBufferCount = 1,
            pCommandBuffers = &cmd,
            signalSemaphoreCount = 1,
            pSignalSemaphores = &tlSem,
        };
        var waitInfo = new VkSemaphoreWaitInfo
        {
            sType = VK_STRUCTURE_TYPE_SEMAPHORE_WAIT_INFO,
            semaphoreCount = 1,
            pSemaphores = &tlSem,
            pValues = &sigVal,
        };

        long d0 = Stopwatch.GetTimestamp();
        Check(vkQueueSubmit(queue, 1, &sub, 0), "vkQueueSubmit");
        Check(vkWaitSemaphores(dev, &waitInfo, ulong.MaxValue), "vkWaitSemaphores");
        long d1 = Stopwatch.GetTimestamp();
        double dispatchUs = (d1 - d0) * 1_000_000.0 / Stopwatch.Frequency;

        void* mapped = null;
        Check(vkMapMemory(dev, mem, 0, 256, 0, &mapped), "vkMapMemory");
        var outSpan = new ReadOnlySpan<uint>(mapped, 64);
        for (uint i = 0; i < 64; i++)
        {
            uint want = i * 3u + 7u;
            if (outSpan[(int)i] != want)
                throw new Exception($"GPU compute mismatch at [{i}]: got {outSpan[(int)i]}, expected {want}");
        }
        vkUnmapMemory(dev, mem);

        // Record loaded Vulkan / GPU driver modules (for M6 inventory)
        var loadedModules = new List<string>();
        foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
        {
            string fn = m.ModuleName;
            if (fn.Contains("vulkan", StringComparison.OrdinalIgnoreCase) ||
                fn.Contains("nv", StringComparison.OrdinalIgnoreCase) ||
                fn.Contains("amd", StringComparison.OrdinalIgnoreCase) ||
                fn.Contains("radv", StringComparison.OrdinalIgnoreCase) ||
                fn.Contains("dxgi", StringComparison.OrdinalIgnoreCase))
            {
                loadedModules.Add(fn);
            }
        }
        loadedModules.Sort(StringComparer.OrdinalIgnoreCase);

        _ = vkDeviceWaitIdle(dev);
        vkDestroySemaphore(dev, tlSem, null);
        vkDestroyCommandPool(dev, cmdPool, null);
        vkDestroyDescriptorPool(dev, dPool, null);
        vkDestroyBuffer(dev, buffer, null);
        vkFreeMemory(dev, mem, null);
        vkDestroyPipeline(dev, finalPipe, null);
        vkDestroyPipelineCache(dev, pipeCache, null);
        vkDestroyPipelineLayout(dev, pipeLayout, null);
        vkDestroyDescriptorSetLayout(dev, dsl, null);
        vkDestroyDevice(dev, null);
        vkDestroyInstance(instance, null);
        NativeLibrary.Free(vkLib);

        Array.Sort(coldPipeUs);
        Array.Sort(warmPipeUs);
        uint apiMaj = props.apiVersion >> 22;
        uint apiMin = (props.apiVersion >> 12) & 0x3FF;
        uint apiPat = props.apiVersion & 0xFFF;

        Console.WriteLine($"probe=vulkan-raw-spirv status=PASS os={RuntimeInformation.OSDescription}");
        Console.WriteLine($"gpu=\"{devName}\" vulkan_api={apiMaj}.{apiMin}.{apiPat} vendor=0x{props.vendorID:X4} device=0x{props.deviceID:X4}");
        Console.WriteLine($"spirv_words={spirv.Length} spirv_bytes={spirv.Length * 4} compute_verify=PASS (64/64 elements: id*3+7)");
        Console.WriteLine($"init_instance_plus_device_ms={initMs:F2}");
        Console.WriteLine($"create_shader_plus_pipeline_cold_us_5 median={coldPipeUs[2]:F2} min={coldPipeUs[0]:F2} max={coldPipeUs[^1]:F2}");
        Console.WriteLine($"create_shader_plus_pipeline_cached_us_5 median={warmPipeUs[2]:F2} min={warmPipeUs[0]:F2} max={warmPipeUs[^1]:F2}");
        Console.WriteLine($"dispatch_plus_timeline_wait_us={dispatchUs:F2}");
        Console.WriteLine($"loaded_gfx_modules={string.Join(",", loadedModules)}");
        return 0;
    }
}
