using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

unsafe class Program
{
    static readonly bool Windows = OperatingSystem.IsWindows();

    static void Main(string[] args)
    {
        if (args is ["images"])
        {
            Images.Emit();
            return;
        }
        Console.WriteLine($"{RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture} .NET {Environment.Version}");
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !(Windows || OperatingSystem.IsLinux()))
            throw new PlatformNotSupportedException();

        foreach (int size in new[] { 4096, 65536, 1048576 })
        {
            // int increment(const int* p) { return *p + 1; } plus zero fill.
            byte[] code = new byte[size];
            // endbr64, mov eax,[rcx] (Linux [rdi]), inc eax, ret
            byte[] leaf = [0xf3, 0x0f, 0x1e, 0xfa, 0x8b, Windows ? (byte)1 : (byte)7, 0xff, 0xc0, 0xc3];
            leaf.CopyTo(code, 0);
            byte[] digest = SHA256.HashData(code);
            void Check()
            {
                if (One(code, digest, 41) != 42) throw new Exception("wrong result");
            }
            for (int i = 0; i < 20; ++i) Check();
            double[] batches = new double[21];
            for (int i = 0; i < batches.Length; ++i)
            {
                long start = Stopwatch.GetTimestamp();
                for (int j = 0; j < 32; ++j) Check();
                batches[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / 32;
            }
            Array.Sort(batches);
            Console.WriteLine($"{size} B min/median/max us per cycle {batches[0]:F2} {batches[10]:F2} {batches[20]:F2}");
        }

        nint vk = NativeLibrary.Load(Windows ? Path.Combine(Environment.SystemDirectory, "vulkan-1.dll") : "libvulkan.so.1");
        var get = (delegate* unmanaged<nint, byte*, nint>)NativeLibrary.GetExport(vk, "vkGetInstanceProcAddr");
        fixed (byte* create = "vkCreateInstance\0"u8, enumerate = "vkEnumerateInstanceVersion\0"u8)
        {
            if (get(0, create) == 0) throw new Exception("missing vkCreateInstance");
            var version = (delegate* unmanaged<uint*, int>)get(0, enumerate);
            uint v;
            if (version == null || version(&v) != 0) throw new Exception("missing Vulkan 1.1+");
            Console.WriteLine($"vkCreateInstance found, loader API {v >> 22}.{v >> 12 & 1023}.{v & 4095}");
        }
        NativeLibrary.Free(vk);
    }

    static int One(byte[] source, byte[] digest, int input)
    {
        nuint n = (nuint)source.Length;
        nint p = Windows ? VirtualAlloc(0, n, 0x3000, 4) : mmap(0, n, 3, 0x22, -1, 0);
        if (p == (Windows ? 0 : -1)) throw new Exception("reserve RW");
        try
        {
            var image = new Span<byte>((void*)p, source.Length);
            source.CopyTo(image);
            Span<byte> actual = stackalloc byte[32];
            SHA256.HashData(image, actual);
            if (!actual.SequenceEqual(digest)) throw new Exception("image hash");
            if (Windows ? !(VirtualProtect(p, n, 0x20, out _) && FlushInstructionCache(-1, p, n))
                        : mprotect(p, n, 5) != 0) throw new Exception("seal RX");
            return ((delegate* unmanaged<int*, int>)p)(&input);
        }
        finally
        {
            if (Windows ? !VirtualFree(p, 0, 0x8000) : munmap(p, n) != 0) throw new Exception("release");
        }
    }

    [DllImport("kernel32")] static extern nint VirtualAlloc(nint p, nuint n, uint type, uint prot);
    [DllImport("kernel32")] static extern bool VirtualProtect(nint p, nuint n, uint prot, out uint old);
    [DllImport("kernel32")] static extern bool FlushInstructionCache(nint process, nint p, nuint n);
    [DllImport("kernel32")] static extern bool VirtualFree(nint p, nuint n, uint type);
    [DllImport("libc")] static extern nint mmap(nint p, nuint n, int prot, int flags, int fd, long offset);
    [DllImport("libc")] static extern int mprotect(nint p, nuint n, int prot);
    [DllImport("libc")] static extern int munmap(nint p, nuint n);
}
