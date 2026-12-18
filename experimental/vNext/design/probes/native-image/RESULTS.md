# native-image: PE32+ and ELF64 executables emitted by our own C# code, no linker

Run 2026-12-18 on the 4070 (Ryzen 7 7800X3D, Windows 11 26300, .NET SDK 11.0.101) and WSL Ubuntu 24.04 (glibc 2.39).

    dotnet run emit.cs -- out            ->  hello.exe 1536 bytes, hello.elf 8689 bytes
    ./out/hello.exe                      ->  hello from an emitted PE32+ (no linker)
                                             vulkan-1.dll: vkEnumerateInstanceVersion = 0x0040416b   (1.4.363, the SDK's loader)
                                             exit 0
    wsl: /tmp/hello.elf                  ->  hello from an emitted ELF64 (no linker)
                                             libvulkan.so.1: vkEnumerateInstanceVersion = 0x00403113  (1.3.275, Ubuntu's loader)
                                             exit 0

- PE: two sections (.text RX, .data RW; none both), imports kernel32 only (GetStdHandle, WriteFile, ExitProcess, LoadLibraryA,
  GetProcAddress), ASLR + NX + high-entropy VA, no base relocations because all code is RIP-relative.
- ELF: ET_DYN (PIE), PT_INTERP /lib64/ld-linux-x86-64.so.2, DT_NEEDED libc.so.6, four R_X86_64_GLOB_DAT relocations
  (write, exit, dlopen, dlsym), an empty DT_HASH, PT_GNU_STACK RW. Calling libc from the entry point without
  __libc_start_main works on glibc 2.39 because ld.so initialises libc before jumping to e_entry.
- Start cost of the emitted PE (startup/time.ps1, 30 runs after 3 warm-ups): median 19.7 ms, p90 26.8, min 14.1, max 50.7,
  including loading vulkan-1.dll.

Still to run elsewhere: `out/hello.elf` on the Steam Machine and on the Deck (SteamOS glibc; dlopen lives in libc.so.6 only
from glibc 2.34, so an older glibc needs DT_NEEDED libdl.so.2 as well).
