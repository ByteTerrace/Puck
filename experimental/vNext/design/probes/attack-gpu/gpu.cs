// x86-64, Vulkan 1.3 with dynamic rendering. Run from probes/, or pass path to spirv-emit/out.
// Query actual allocation requirements. Create the design's pipeline without a surface or submission.
using System.Diagnostics;
using System.Runtime.InteropServices;

unsafe {
    if (RuntimeInformation.ProcessArchitecture != Architecture.X64) throw new NotSupportedException();
    bool win = OperatingSystem.IsWindows();
    var loader = NativeLibrary.Load(win ? "vulkan-1.dll" : "libvulkan.so.1");
    if (!win) NativeLibrary.Load("libxcb.so.1");
    var proc = NativeLibrary.GetExport(loader,"vkGetInstanceProcAddr");
    var blocks = new List<nint>();
    // C ABI structures, offsets in 32-bit words. All unspecified fields zero.
    uint* Info(uint tag=0) {
        var p=(uint*)NativeMemory.AllocZeroed(256);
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
    var pd=devices[args.Length>1 ? int.Parse(args[1]) : 0];
    byte* props=stackalloc byte[2048];
    ((delegate* unmanaged<nint,byte*,void>)Fn(inst,"GetPhysicalDeviceProperties"))(pd,props);
    Console.WriteLine($"device={Marshal.PtrToStringUTF8((nint)(props+20))} driver={*(uint*)(props+4):X}");
    if (!win) Console.WriteLine(string.Join(" ", File.ReadLines("/proc/self/maps")
        .Where(s=>s.Contains(".so")).Select(s=>Path.GetFileName(s.Split(' ')[^1])).Distinct().Order()));
    if (*(uint*)props < app[11]) throw new Exception("needs Vulkan 1.3");
    var queues=(delegate* unmanaged<nint,uint*,uint*,void>)Fn(inst,"GetPhysicalDeviceQueueFamilyProperties");
    queues(pd,&count,null);
    uint* q=stackalloc uint[(int)count*6];
    queues(pd,&count,q);
    uint family=0;
    while(family<count && (q[6*family]&1)==0) family++;
    if(family==count) throw new Exception("no graphics queue");
    var queue=Info(2); queue[5]=family; queue[6]=1; Ptr(queue,8,Info());
    var dynamicRendering=Info(1000044003); dynamicRendering[4]=1;
    var device=Info(3); Ptr(device,2,dynamicRendering); device[5]=1; Ptr(device,6,queue);
    var dev=Create(inst,"Device",pd,device);
    void Destroy(string kind,nint obj) =>
        ((delegate* unmanaged<nint,nint,nint,void>)Fn(inst,"Destroy"+kind))(dev,obj,0);
    foreach (uint w in new uint[]{1,511,512}) {
        uint h=w==511?513:w;
        var im=Info(14); im[5]=1; im[6]=37; im[7]=w; im[8]=h; // 2D RGBA8_UNORM optimal
        im[9]=im[10]=im[11]=im[12]=1; im[14]=16; // depth, mips, layers, samples, color attachment
        var image=Create(inst,"Image",dev,im);
        var m=(ulong*)Info();
        ((delegate* unmanaged<nint,nint,ulong*,void>)Fn(inst,"GetImageMemoryRequirements"))(dev,image,m);
        Console.WriteLine($"{w}x{h} raw={w*h*4} size={m[0]} align={m[1]} types={(uint)m[2]:X}");
        Destroy("Image",image);
    }
    nint Shader(string stage) {
        var bytes=File.ReadAllBytes(Path.Combine(args.FirstOrDefault()??"spirv-emit/out",$"shape.{stage}.spv"));
        fixed(byte* p=bytes) {
            var shader=Info(16); shader[6]=(uint)bytes.Length; Ptr(shader,8,p);
            return Create(inst,"ShaderModule",dev,shader);
        }
    }
    var vert=Shader("vert"); var frag=Shader("frag");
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
    double[] times=new double[11];
    for(int i=0;i<times.Length;i++) {
        nint handle;
        long start=Stopwatch.GetTimestamp();
        Check(build(dev,0,1,pipeline,0,&handle));
        times[i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Destroy("Pipeline",handle);
    }
    Console.WriteLine("pipeline ms (first, then ten repeats, no explicit cache): "+string.Join(" ",times.Select(t=>t.ToString("F4"))));
    Destroy("PipelineLayout",layout); Destroy("ShaderModule",vert); Destroy("ShaderModule",frag);
    ((delegate* unmanaged<nint,nint,void>)Fn(inst,"DestroyDevice"))(dev,0);
    ((delegate* unmanaged<nint,nint,void>)Fn(inst,"DestroyInstance"))(inst,0);
    foreach(nint b in blocks) NativeMemory.Free((void*)b);
}
