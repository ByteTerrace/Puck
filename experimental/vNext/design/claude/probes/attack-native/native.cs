// x64 Windows only. Run with dotnet run -c Release --file native.cs.
// The OS calls a leaf with a context pointer. Wait for that worker before reuse.
using System.Runtime.InteropServices;
using System.Diagnostics;
using static Win;

if (args is ["--hold"]) {
    Console.WriteLine("ready");
    Console.ReadLine();
    return;
}
unsafe {
    var info = stackalloc byte[64];
    GetSystemInfo(info);
    int page = *(int*)(info+4);
    Console.WriteLine($"page={page}, reservation granularity={*(int*)(info+40)}");
    if (page != 4096 || RuntimeInformation.ProcessArchitecture != Architecture.X64) throw new NotSupportedException();
    var pool = VirtualAlloc(null, 5*4096, 0x3000, 4);
    if (pool == null) throw new Exception("reserve+commit failed");
    void Seal(byte* p, uint protection) {
        if (!VirtualProtect(p,4096,protection,out _) || !FlushInstructionCache(-1,p,4096))
            throw new Exception("protect/flush failed");
    }
    // Two different callees. Two identical clients, each followed by its own slot page.
    pool[0]=0xb8; *(int*)(pool+1)=11; pool[5]=0xc3;    // mov eax,11; ret
    pool[8]=0xb8; *(int*)(pool+9)=22; pool[13]=0xc3;
    // Windows pool work callback(instance, context, work). Store rsp%16, MXCSR and marker.
    Convert.FromHexString("4889E083E00F89020FAE5A04C742082A000000C3").CopyTo(new Span<byte>(pool+16,20));
    Seal(pool,0x20);
    byte* Client(int i) {
        var p = pool+(1+2*i)*page;
        Convert.FromHexString("FF25FA0F0000").CopyTo(new Span<byte>(p,6)); // tail jmp [rip+4090]
        *(byte**)(p+page) = pool+i*8;
        Seal(p,0x20);
        Seal(p+page,2);
        return p;
    }
    int Call(byte* p) => ((delegate* unmanaged<int>)p)();
    var a=Client(0);
    var b=Client(1);
    Console.WriteLine($"A={Call(a)}, B reusing A={Call(a)}, B mapped separately={Call(b)}, A again={Call(a)}");
    int* context = stackalloc int[3];
    context[2]=0;
    var work = CreateThreadpoolWork(pool+16, context, 0);
    if (work==0) throw new Exception("no work handle");
    SubmitThreadpoolWork(work);
    WaitForThreadpoolWorkCallbacks(work,false);
    CloseThreadpoolWork(work);
    Console.WriteLine($"OS worker entry rsp%16={context[0]}, MXCSR={context[1]:X}, marker={context[2]}");
    if (context[2]!=42) throw new Exception("missed callback");
    bool released = VirtualFree(a,0,0x8000);
    Console.WriteLine($"MEM_RELEASE interior={released}, error={Marshal.GetLastPInvokeError()}");
    if (released || !VirtualFree(pool,0,0x8000)) throw new Exception("unexpected release");
}

// Same-volume update using disposable copies in the probe's ignored build directory.
var app = Path.Combine(AppContext.BaseDirectory, "native.exe");
var dir = Directory.CreateDirectory(Path.Combine("obj",Guid.NewGuid().ToString("N"))).FullName;
var live = Path.Combine(dir,"puck.exe");
var prev = Path.Combine(dir,"puck.prev");
var next = Path.Combine(dir,"puck.new");
foreach (string ext in new[]{"dll","deps.json","runtimeconfig.json"}) {
    var name="native."+ext;
    File.Copy(Path.Combine(AppContext.BaseDirectory,name),Path.Combine(dir,name));
}
File.Copy(app,live);
File.Copy(app,next);
using var child = Process.Start(new ProcessStartInfo(live,"--hold"){
    UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, RedirectStandardOutput=true
})!;
try {
    if (child.StandardOutput.ReadLine()!="ready") throw new Exception("child failed");
    if (!MoveFileExW(live,prev,8)) throw new System.ComponentModel.Win32Exception();
    Console.WriteLine($"stop after rename: live={File.Exists(live)}, prev={File.Exists(prev)}, next={File.Exists(next)}");
    if (!MoveFileExW(next,live,8)) throw new System.ComponentModel.Win32Exception();
    bool second=MoveFileExW(live,prev,8);
    Console.WriteLine($"next update with existing prev={second}, error={Marshal.GetLastPInvokeError()}");
} finally {
    child.StandardInput.Close();
    child.WaitForExit();
}
static unsafe class Win {
    [DllImport("kernel32", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    internal static extern bool MoveFileExW(string from, string to, uint flags);
    [DllImport("kernel32")] internal static extern void GetSystemInfo(byte* info);
    [DllImport("kernel32")] internal static extern byte* VirtualAlloc(byte* p,nuint n,uint flags,uint prot);
    [DllImport("kernel32")] internal static extern bool VirtualProtect(byte* p,nuint n,uint prot,out uint old);
    [DllImport("kernel32",SetLastError=true)] internal static extern bool VirtualFree(byte* p,nuint n,uint flags);
    [DllImport("kernel32")] internal static extern bool FlushInstructionCache(nint h,byte* p,nuint n);
    [DllImport("kernel32")] internal static extern nint CreateThreadpoolWork(byte* fn,int* context,nint env);
    [DllImport("kernel32")] internal static extern void SubmitThreadpoolWork(nint work);
    [DllImport("kernel32")] internal static extern void WaitForThreadpoolWorkCallbacks(nint work,bool cancel);
    [DllImport("kernel32")] internal static extern void CloseThreadpoolWork(nint work);
}
