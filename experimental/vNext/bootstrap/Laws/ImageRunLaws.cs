using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The fixture images run: mapped in two phases as spec/image.md §5 says (bases, then sealed slots, W^X), then called,
/// on Windows through a Win64 → Puck thunk and on Linux directly (the Puck ABI is System V's registers).
/// </summary>
public static unsafe partial class ImageRunLaws {
    static void RequireHost() {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux())) {
            throw new LawFailure("not run: the fixture images require x86-64 Windows or Linux");
        }
    }

    [Law("image/run-answer-caller")]
    public static void AnswerCaller() {
        RequireHost();
        using var answer = Mapped.Map(Images.Answer, []);
        using var caller = Mapped.Map(Images.Caller, [answer.Base + (nint)Images.Answer.Exports[0].Offset]);
        Assert.Equal(42u, Call0(answer.Base), "answer()");
        Assert.Equal(1042u, Call0(caller.Base + (nint)Images.Caller.Exports[0].Offset), "caller(), through slot 0 into answer");
    }

    [Law("image/run-hello")]
    public static void Hello() {
        RequireHost();
        // host.log, as a Puck-ABI function: store (rdi, rsi) into a cell and return.
        using var cell = Mapped.Data(64);
        var log = new List<byte> { 0x48, 0xB8 };
        log.AddRange(BitConverter.GetBytes((long)cell.Base));                  // mov rax, cell
        log.AddRange([0x48, 0x89, 0x38, 0x48, 0x89, 0x70, 0x08, 0xC3]);       // mov [rax], rdi; mov [rax+8], rsi; ret
        using var logCode = Mapped.Code([.. log]);
        using var host = Mapped.Data(HostTable.Size);
        HostTable.InterfaceHash.Bytes.CopyTo(new Span<byte>((void*)host.Base, 32));
        *(nint*)(host.Base + HostTable.Offset(0)) = logCode.Base;
        using var hello = Mapped.Map(Images.Hello, []);
        var result = CallPuck2(hello.Base, host.Base, 0);
        Assert.Equal(0u, result, "hello's run returns 0");
        var ptr = *(nint*)cell.Base;
        var len = *(long*)(cell.Base + 8);
        Assert.Equal("hello, puck", Encoding.ASCII.GetString((byte*)ptr, (int)len), "the line hello gave host.log");
    }

    static uint Call0(nint f) => ((delegate* unmanaged<uint>)f)();

    /// <summary>Calls a Puck-ABI function of two pointer arguments.</summary>
    static uint CallPuck2(nint f, nint a, nint b) {
        if (!OperatingSystem.IsWindows()) {
            return ((delegate* unmanaged<nint, nint, uint>)f)(a, b);
        }
        var t = new List<byte> { 0x57, 0x56, 0x48, 0x83, 0xEC, 0x08, 0x48, 0x89, 0xCF, 0x48, 0x89, 0xD6, 0x48, 0xB8 };
        t.AddRange(BitConverter.GetBytes((long)f));
        t.AddRange([0xFF, 0xD0, 0x48, 0x83, 0xC4, 0x08, 0x5E, 0x5F, 0xC3]);  // call rax; add rsp, 8; pop rsi; pop rdi; ret
        using var thunk = Mapped.Code([.. t]);
        return ((delegate* unmanaged<nint, nint, uint>)thunk.Base)(a, b);
    }

    sealed class Mapped(nint b, nuint size) : IDisposable {
        public nint Base { get; } = b;

        public static Mapped Map(Pkm image, nint[] slots) {
            var size = (nuint)image.Extent;
            var m = new Mapped(Os.Alloc(size), size);
            Marshal.Copy(image.Text, 0, m.Base, image.Text.Length);
            if (image.Const.Length > 0) {
                Marshal.Copy(image.Const, 0, m.Base + (nint)image.ConstRva, image.Const.Length);
            }
            for (var i = 0; i < slots.Length; i++) {
                *(nint*)(m.Base + (nint)image.BindingRva + 8 * i) = slots[i];
            }
            Os.Protect(m.Base, (nuint)image.ConstRva, executable: true);
            if (size > image.ConstRva) {
                Os.Protect(m.Base + (nint)image.ConstRva, size - image.ConstRva, executable: false);
            }
            return m;
        }

        public static Mapped Code(byte[] code) {
            var m = new Mapped(Os.Alloc(4096), 4096);
            Marshal.Copy(code, 0, m.Base, code.Length);
            Os.Protect(m.Base, 4096, executable: true);
            return m;
        }

        public static Mapped Data(int bytes) {
            var size = (nuint)((bytes + 4095) / 4096 * 4096);
            return new Mapped(Os.Alloc(size), size);
        }

        public void Dispose() => Os.Free(Base, size);
    }

    static partial class Os {
        public static nint Alloc(nuint size) {
            var p = OperatingSystem.IsWindows() ? VirtualAlloc(0, size, 0x3000, 0x04) : mmap(0, size, 3, 0x22, -1, 0);
            Assert.True(p != 0 && p != -1, "the fixture mapping could not allocate");
            return p;
        }

        public static void Protect(nint at, nuint size, bool executable) {
            var ok = OperatingSystem.IsWindows()
                ? VirtualProtect(at, size, executable ? 0x20u : 0x02u, out _) != 0
                : mprotect(at, size, executable ? 5 : 1) == 0;
            Assert.True(ok, "the fixture mapping could not be protected");
            if (OperatingSystem.IsWindows() && executable) {
                FlushInstructionCache(GetCurrentProcess(), at, size);
            }
        }

        public static void Free(nint at, nuint size) {
            if (OperatingSystem.IsWindows()) {
                VirtualFree(at, 0, 0x8000);
            } else {
                munmap(at, size);
            }
        }

        [LibraryImport("kernel32")] private static partial nint VirtualAlloc(nint address, nuint size, uint type, uint protect);
        [LibraryImport("kernel32")] private static partial int VirtualProtect(nint address, nuint size, uint protect, out uint old);
        [LibraryImport("kernel32")] private static partial int VirtualFree(nint address, nuint size, uint type);
        [LibraryImport("kernel32")] private static partial int FlushInstructionCache(nint process, nint address, nuint size);
        [LibraryImport("kernel32")] private static partial nint GetCurrentProcess();
        [LibraryImport("libc", EntryPoint = "mmap")] private static partial nint mmap(nint address, nuint size, int prot, int flags, int fd, nint offset);
        [LibraryImport("libc", EntryPoint = "mprotect")] private static partial int mprotect(nint address, nuint size, int prot);
        [LibraryImport("libc", EntryPoint = "munmap")] private static partial int munmap(nint address, nuint size);
    }
}
