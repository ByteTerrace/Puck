#:property AllowUnsafeBlocks=true
// x64 Vulkan 1.3. Pipeline setup follows vNext claude/probes/attack-gpu, KHR queries
// extend agy/probes/attack-vk-env to every executable, format and captured representation.
using System.Runtime.InteropServices;
using System.Security.Cryptography;

unsafe {
    if (RuntimeInformation.ProcessArchitecture != Architecture.X64) throw new NotSupportedException();
    bool win = OperatingSystem.IsWindows();
    var loader = NativeLibrary.Load(win ? "vulkan-1.dll" : "libvulkan.so.1");
    var proc = NativeLibrary.GetExport(loader,"vkGetInstanceProcAddr");
    var blocks = new List<nint>();
    // C ABI structures, offsets in 32-bit words. All unspecified fields zero.
    uint* Info(uint tag=0, nuint bytes=256) {
        var p=(uint*)NativeMemory.AllocZeroed(bytes);
        blocks.Add((nint)p);
        *p=tag;
        return p;
    }
    void Ptr(uint* p, int word, void* value) => *(void**)(p+word)=value;
    void Check(int r) { if(r!=0) throw new Exception($"VkResult {r}"); }
    nint Fn(nint instance, string name) {
        nint s=Marshal.StringToCoTaskMemUTF8("vk"+name);
        nint f=((delegate* unmanaged<nint,nint,nint>)proc)(instance,s);
        Marshal.FreeCoTaskMem(s);
        return f!=0 ? f : throw new Exception(name);
    }
    nint Create(nint instance, string kind, nint parent, uint* info) {
        nint h;
        Check(((delegate* unmanaged<nint,uint*,nint,nint*,int>)Fn(instance,"Create"+kind))(parent,info,0,&h));
        return h;
    }
    var app=Info(); app[11]=(1u<<22)|(3u<<12);
    var ci=Info(1); Ptr(ci,6,app);
    nint instance;
    Check(((delegate* unmanaged<uint*,nint,nint*,int>)Fn(0,"CreateInstance"))(ci,0,&instance));
    var inst=instance;
    var enumerate=(delegate* unmanaged<nint,uint*,nint*,int>)Fn(inst,"EnumeratePhysicalDevices");
    uint count;
    Check(enumerate(inst,&count,null));
    if(count==0) throw new Exception("no devices");
    nint* devices=stackalloc nint[(int)count];
    Check(enumerate(inst,&count,devices));
    var root = args.FirstOrDefault() ?? "fixtures";
    var selected = args.Length > 1 ? int.Parse(args[1]) : 0;
    if ((uint)selected >= count) throw new ArgumentException("device index");
    var pd = devices[selected];
    var props = Info(1000059001, 2048);
    var driver = Info(1000196000, 1024);
    Ptr(props, 2, driver);
    ((delegate* unmanaged<nint,uint*,void>)Fn(inst,"GetPhysicalDeviceProperties2"))(pd, props);
    string Str(void* p) => Marshal.PtrToStringUTF8((nint)p)!;
    Console.WriteLine($"device[{selected}]={Str(props+9)} driver={props[5]:X} {Str(driver+5)} {Str(driver+69)} id={driver[4]}");
    if (props[4] < app[11]) throw new Exception("requires Vulkan 1.3");
    if (!win && driver[4] != 3) throw new Exception("Select a RADV device with the second argument");

    var queues=(delegate* unmanaged<nint,uint*,uint*,void>)Fn(inst,"GetPhysicalDeviceQueueFamilyProperties");
    queues(pd,&count,null);
    uint* q=stackalloc uint[(int)count*6];
    queues(pd,&count,q);
    uint family=0;
    while(family<count && (q[6*family]&3)!=3) family++;
    if(family==count) throw new Exception("no graphics+compute queue");
    var queue=Info(2); queue[5]=family; queue[6]=1; Ptr(queue,8,Info());
    var dynamicRendering=Info(1000044003); dynamicRendering[4]=1;
    var device=Info(3); Ptr(device,2,dynamicRendering); device[5]=1; Ptr(device,6,queue);
    var execFeature = Info(1000269000);
    var features = Info(1000059000);
    Ptr(features, 2, execFeature);
    ((delegate* unmanaged<nint,uint*,void>)Fn(inst,"GetPhysicalDeviceFeatures2"))(pd, features);
    if (execFeature[4] == 0) throw new Exception("pipelineExecutableInfo unavailable");
    Ptr(dynamicRendering, 2, execFeature);
    var extension = Marshal.StringToCoTaskMemUTF8("VK_KHR_pipeline_executable_properties");
    device[12] = 1; // enabledExtensionCount, after the two legacy layer fields
    Ptr(device, 14, &extension);
    var dev=Create(inst,"Device",pd,device);
    void Destroy(string kind,nint obj) =>
        ((delegate* unmanaged<nint,nint,nint,void>)Fn(inst,"Destroy"+kind))(dev,obj,0);
    Marshal.FreeCoTaskMem(extension);
    const uint Capture = 0x40 | 0x80; // statistics and internal representations
    var getProps = (delegate* unmanaged<nint,uint*,uint*,Executable*,int>)Fn(inst,"GetPipelineExecutablePropertiesKHR");
    var getStats = (delegate* unmanaged<nint,uint*,uint*,Stat*,int>)Fn(inst,"GetPipelineExecutableStatisticsKHR");
    var getReps = (delegate* unmanaged<nint,uint*,uint*,Rep*,int>)Fn(inst,"GetPipelineExecutableInternalRepresentationsKHR");
    Directory.CreateDirectory("out/reps");

    void Report(string variant, string kind, nint handle) {
        var pi = Info(1000269001);
        Ptr(pi, 4, (void*)handle);
        uint n = 0;
        Check(getProps(dev, pi, &n, null));
        if (n == 0) throw new Exception("no executable");
        var props = new Executable[n];
        foreach (ref var p in props.AsSpan()) p.Type = 1000269002;
        fixed (Executable* p = props) {
            Check(getProps(dev, pi, &n, p));
            for (uint x = 0; x < n; x++) {
                var ei = Info(1000269003);
                Ptr(ei, 4, (void*)handle);
                ei[6] = x;
                Console.WriteLine($"{variant} {kind}[{x}] {Str(p[x].Name)} stages=0x{p[x].Stages:X} subgroup={p[x].Subgroup}");
                uint ns = 0;
                Check(getStats(dev, ei, &ns, null));
                if (ns == 0) throw new Exception("no statistics");
                var stats = new Stat[ns];
                foreach (ref var stat in stats.AsSpan()) stat.Type = 1000269004;
                fixed (Stat* s = stats) {
                    Check(getStats(dev, ei, &ns, s));
                    for (int i = 0; i < ns; i++) {
                        var v = s[i].Value;
                        var value = s[i].Format switch {
                            0 => ((uint)v != 0).ToString(), 1 => ((long)v).ToString(),
                            2 => v.ToString(), 3 => BitConverter.UInt64BitsToDouble(v).ToString("R"),
                            _ => throw new Exception("unknown statistic format")
                        };
                        Console.WriteLine($"  {Str(s[i].Name)}={value} [{s[i].Format}] {Str(s[i].Description)}");
                    }
                }
                uint nr = 0;
                Check(getReps(dev, ei, &nr, null));
                if (nr == 0) Console.WriteLine("  no internal representations");
                var reps = new Rep[nr];
                foreach (ref var rep in reps.AsSpan()) rep.Type = 1000269005;
                fixed (Rep* r = reps) {
                    Check(getReps(dev, ei, &nr, r));
                    for (int i = 0; i < nr; i++) {
                        r[i].Data = NativeMemory.AllocZeroed(r[i].Size);
                        blocks.Add((nint)r[i].Data);
                    }
                    Check(getReps(dev, ei, &nr, r));
                    for (int i = 0; i < nr; i++) {
                        var bytes = new ReadOnlySpan<byte>(r[i].Data, checked((int)r[i].Size));
                        string path = $"out/reps/{variant}-{kind}-{x}-{i}." + (r[i].Text != 0 ? "txt" : "bin");
                        File.WriteAllBytes(path, bytes);
                        Console.WriteLine($"  {Str(r[i].Name)} {path} {bytes.Length} B sha256={Convert.ToHexString(SHA256.HashData(bytes))}");
                    }
                }
            }
        }
    }

    nint Shader(string variant, string stage) {
        var bytes=File.ReadAllBytes(Path.Combine(root,variant,$"shape.{stage}.spv"));
        fixed(byte* p=bytes) {
            var shader=Info(16); shader[6]=(uint)bytes.Length; Ptr(shader,8,p);
            return Create(inst,"ShaderModule",dev,shader);
        }
    }
    var vert=Shader("ours", "vert"); // isolate fragment changes
    var frag=Shader("ours", "frag");
    var range=Info(17); range[2]=32; // vertex|fragment, offset 0
    var li=Info(30); li[8]=1; Ptr(li,10,range);
    var layout=Create(inst,"PipelineLayout",dev,li);
    uint* stages=Info(18);
    var main=Info(0x6e69616d);
    stages[5]=1; Ptr(stages,6,(void*)vert); Ptr(stages,8,main);
    stages[12]=18; stages[17]=16; Ptr(stages,18,(void*)frag); Ptr(stages,20,main);
    var pipeline=Info(28); pipeline[5]=2; Ptr(pipeline,6,stages); Ptr(pipeline,8,Info(19));
    var format=Info(1000044002); format[5]=1; Ptr(format,6,Info(37)); Ptr(pipeline,2,format);
    var assembly=Info(20); assembly[5]=3; Ptr(pipeline,10,assembly);
    var viewport=Info(22); viewport[5]=viewport[8]=1; Ptr(pipeline,14,viewport);
    var vp=(float*)Info(); vp[2]=vp[3]=512; vp[5]=1; Ptr(viewport,6,vp);
    var sc=Info(); sc[2]=sc[3]=512; Ptr(viewport,10,sc);
    var raster=Info(23); ((float*)raster)[14]=1; Ptr(pipeline,16,raster); // lineWidth at byte 56
    var ms=Info(24); ms[5]=1; Ptr(pipeline,18,ms);
    var blend=Info(26); blend[7]=1; Ptr(pipeline,22,blend);
    var attachment=Info(); attachment[7]=15; Ptr(blend,8,attachment);
    Ptr(pipeline,26,(void*)layout);
    var build=(delegate* unmanaged<nint,nint,uint,uint*,nint,nint*,int>)Fn(inst,"CreateGraphicsPipelines");
    pipeline[4]=Capture;
    var binding=Info(); binding[1]=7; binding[2]=1; binding[3]=32; // SSBO, count 1, compute
    var di=Info(32); di[5]=1; Ptr(di,6,binding);
    var set=Create(inst,"DescriptorSetLayout",dev,di);
    var cli=Info(30); cli[5]=1; Ptr(cli,6,&set);
    var computeLayout=Create(inst,"PipelineLayout",dev,cli);
    var compute=Info(29); compute[4]=Capture;
    compute[6]=18; compute[11]=32; Ptr(compute,14,main); Ptr(compute,18,(void*)computeLayout);
    var buildCompute=(delegate* unmanaged<nint,nint,uint,uint*,nint,nint*,int>)Fn(inst,"CreateComputePipelines");
    foreach (var variant in new[] { "ours", "opt" }) {
        if (variant != "ours") frag=Shader(variant, "frag");
        Ptr(stages,18,(void*)frag);
        nint handle;
        Check(build(dev,0,1,pipeline,0,&handle));
        Report(variant, "graphics", handle);
        Destroy("Pipeline",handle);
        Destroy("ShaderModule",frag);
        var cs=Shader(variant,"comp");
        Ptr(compute,12,(void*)cs);
        Check(buildCompute(dev,0,1,compute,0,&handle));
        Report(variant, "compute", handle);
        Destroy("Pipeline",handle);
        Destroy("ShaderModule",cs);
    }
    Destroy("PipelineLayout",computeLayout);
    Destroy("DescriptorSetLayout",set);
    Destroy("PipelineLayout",layout);
    Destroy("ShaderModule",vert);
    ((delegate* unmanaged<nint,nint,void>)Fn(inst,"DestroyDevice"))(dev,0);
    ((delegate* unmanaged<nint,nint,void>)Fn(inst,"DestroyInstance"))(inst,0);
    foreach(nint b in blocks) NativeMemory.Free((void*)b);
}

unsafe struct Executable {
    public uint Type;
    public nint Next;
    public uint Stages;
    public fixed byte Name[256], Description[256];
    public uint Subgroup;
}

unsafe struct Stat {
    public uint Type;
    public nint Next;
    public fixed byte Name[256], Description[256];
    public uint Format;
    public ulong Value;
}

unsafe struct Rep {
    public uint Type;
    public nint Next;
    public fixed byte Name[256], Description[256];
    public uint Text;
    public nuint Size;
    public void* Data;
}
