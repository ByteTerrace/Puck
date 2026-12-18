// Attack probe for core.md section 8 and risk table row 2 ("Linux ELF64 dynamic stub complexity"), which the
// design left untested. C# writes an ELF64 ET_EXEC with no linker: PT_INTERP=/lib64/ld-linux-x86-64.so.2,
// DT_NEEDED libc.so.6, six imports bound by R_X86_64_GLOB_DAT. Its hand-encoded code dlopens the glibc-linked
// Vulkan loader, creates an instance, enumerates devices (Mesa drivers load into the process), then lists the
// shared objects and threads the process now holds. Run the output on Linux: see results.txt.
using System.Buffers.Binary;
using System.Text;

const ulong Base = 0x400000, RwBase = 0x401000;
byte[] f = new byte[0x1200];
int cur = 0x40 + 6 * 56;                                  // after ELF header + 6 program headers
int Put(byte[] b, int align = 1) { cur = (cur + align - 1) / align * align; int at = cur; b.CopyTo(f, at); cur += b.Length; return at; }
int PutStr(string s) => Put(Encoding.ASCII.GetBytes(s + "\0"));
void U16(int o, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(o), v);
void U32(int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(o), v);
void U64(int o, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(f.AsSpan(o), v);

int interp = PutStr("/lib64/ld-linux-x86-64.so.2");
int interpLen = "/lib64/ld-linux-x86-64.so.2".Length + 1;

// .dynstr
string[] imports = ["printf", "dlopen", "dlsym", "dlerror", "system", "exit"];
var dynstr = new List<byte> { 0 };
int libcName = dynstr.Count; dynstr.AddRange(Encoding.ASCII.GetBytes("libc.so.6\0"));
var symName = new int[imports.Length];
for (int i = 0; i < imports.Length; i++) { symName[i] = dynstr.Count; dynstr.AddRange(Encoding.ASCII.GetBytes(imports[i] + "\0")); }
int strtab = Put(dynstr.ToArray(), 8);

// .dynsym: null + one undefined global function per import
var dynsym = new byte[24 * (imports.Length + 1)];
for (int i = 0; i < imports.Length; i++)
{
    int o = 24 * (i + 1);
    BinaryPrimitives.WriteUInt32LittleEndian(dynsym.AsSpan(o), (uint)symName[i]);
    dynsym[o + 4] = 0x12;                                // STB_GLOBAL | STT_FUNC, st_shndx = SHN_UNDEF
}
int symtab = Put(dynsym, 8);

// DT_HASH: one empty bucket (nothing is exported)
var hash = new byte[4 * (2 + 1 + imports.Length + 1)];
BinaryPrimitives.WriteUInt32LittleEndian(hash.AsSpan(0), 1);
BinaryPrimitives.WriteUInt32LittleEndian(hash.AsSpan(4), (uint)(imports.Length + 1));
int hashAt = Put(hash, 8);

// GOT lives in the RW segment; one R_X86_64_GLOB_DAT per import
const int gotOff = 0x100, iciOff = 0x140, instOff = 0x180, countOff = 0x188;
ulong Got(int i) => RwBase + gotOff + (ulong)(8 * i);
var rela = new byte[24 * imports.Length];
for (int i = 0; i < imports.Length; i++)
{
    BinaryPrimitives.WriteUInt64LittleEndian(rela.AsSpan(24 * i), Got(i));
    BinaryPrimitives.WriteUInt64LittleEndian(rela.AsSpan(24 * i + 8), ((ulong)(i + 1) << 32) | 6);
}
int relaAt = Put(rela, 8);

// read-only strings used by the code
ulong V(int fileOff) => Base + (ulong)fileOff;
ulong sStart = V(PutStr("puck-elf: emitted ELF64 entered via ld.so; calling dlopen(\"libvulkan.so.1\")"));
ulong sLib = V(PutStr("libvulkan.so.1"));
ulong sGipa = V(PutStr("vkGetInstanceProcAddr"));
ulong sCreate = V(PutStr("vkCreateInstance"));
ulong sEnum = V(PutStr("vkEnumeratePhysicalDevices"));
ulong fDl = V(PutStr("puck-elf: dlopen handle=%p\n"));
ulong fCreate = V(PutStr("puck-elf: vkCreateInstance=%d\n"));
ulong fEnum = V(PutStr("puck-elf: vkEnumeratePhysicalDevices=%d count=%u\n"));
ulong fErr = V(PutStr("puck-elf: dlopen failed: %s\n"));
ulong sCmd = V(PutStr("echo \"puck-elf: threads=$(ls /proc/$PPID/task | wc -l)\"; echo \"puck-elf: loaded_so=$(grep -oE '[^/ ]+[.]so[.0-9]*$' /proc/$PPID/maps | sort -u | tr '\\n' ' ')\""));
ulong fStartFmt = V(PutStr("%s\n"));

// ---- code ----
cur = (cur + 15) / 16 * 16;
int codeAt = cur;
var c = new List<byte>();
var fix = new List<(int at, string label)>();
var labels = new Dictionary<string, int>();
ulong Pc() => Base + (ulong)(codeAt + c.Count);
void E(params byte[] b) => c.AddRange(b);
void Rip(ulong target) { long d = (long)target - (long)(Pc() + 4); c.AddRange(BitConverter.GetBytes(checked((int)d))); }
void Call(int imp) { E(0xFF, 0x15); Rip(Got(imp)); }
void Jcc(byte cc, string l) { E(0x0F, cc); fix.Add((c.Count, l)); E(0, 0, 0, 0); }
const int PRINTF = 0, DLOPEN = 1, DLSYM = 2, DLERROR = 3, SYSTEM = 4, EXIT = 5;

E(0x48, 0x83, 0xE4, 0xF0);                                // and rsp, -16
E(0x48, 0x8D, 0x3D); Rip(fStartFmt);                      // lea rdi, "%s\n"
E(0x48, 0x8D, 0x35); Rip(sStart);                         // lea rsi, msg
E(0x31, 0xC0); Call(PRINTF);                              // xor eax,eax; printf
E(0x48, 0x8D, 0x3D); Rip(sLib); E(0xBE, 2, 0, 0, 0);      // lea rdi, "libvulkan.so.1"; mov esi, RTLD_NOW
Call(DLOPEN);
E(0x48, 0x89, 0xC3);                                      // mov rbx, rax
E(0x48, 0x8D, 0x3D); Rip(fDl); E(0x48, 0x89, 0xDE);       // lea rdi, fmt; mov rsi, rbx
E(0x31, 0xC0); Call(PRINTF);
E(0x48, 0x85, 0xDB); Jcc(0x84, "fail");                   // test rbx,rbx; jz fail
E(0x48, 0x89, 0xDF); E(0x48, 0x8D, 0x35); Rip(sGipa);     // mov rdi, rbx; lea rsi, "vkGetInstanceProcAddr"
Call(DLSYM);
E(0x49, 0x89, 0xC4);                                      // mov r12, rax
E(0x31, 0xFF); E(0x48, 0x8D, 0x35); Rip(sCreate);         // xor edi,edi; lea rsi, "vkCreateInstance"
E(0x41, 0xFF, 0xD4);                                      // call r12
E(0x48, 0x8D, 0x3D); Rip(RwBase + iciOff);                // lea rdi, ici
E(0x31, 0xF6);                                            // xor esi, esi
E(0x48, 0x8D, 0x15); Rip(RwBase + instOff);               // lea rdx, instance
E(0xFF, 0xD0);                                            // call rax
E(0x41, 0x89, 0xC5);                                      // mov r13d, eax
E(0x48, 0x8D, 0x3D); Rip(fCreate); E(0x44, 0x89, 0xEE);   // lea rdi, fmt; mov esi, r13d
E(0x31, 0xC0); Call(PRINTF);
E(0x45, 0x85, 0xED); Jcc(0x85, "done");                   // test r13d,r13d; jnz done
E(0x48, 0x8B, 0x3D); Rip(RwBase + instOff);               // mov rdi, [instance]
E(0x48, 0x8D, 0x35); Rip(sEnum); E(0x41, 0xFF, 0xD4);     // lea rsi, "vkEnumeratePhysicalDevices"; call r12
E(0x48, 0x8B, 0x3D); Rip(RwBase + instOff);               // mov rdi, [instance]
E(0x48, 0x8D, 0x35); Rip(RwBase + countOff);              // lea rsi, count
E(0x31, 0xD2); E(0xFF, 0xD0);                             // xor edx,edx; call rax
E(0x89, 0xC6); E(0x8B, 0x15); Rip(RwBase + countOff);     // mov esi, eax; mov edx, [count]
E(0x48, 0x8D, 0x3D); Rip(fEnum); E(0x31, 0xC0); Call(PRINTF);
labels["done"] = c.Count;
E(0x48, 0x8D, 0x3D); Rip(sCmd); Call(SYSTEM);             // system(list .so + threads)
E(0x31, 0xFF); Call(EXIT);                                // exit(0)
labels["fail"] = c.Count;
Call(DLERROR); E(0x48, 0x89, 0xC6);                       // mov rsi, rax
E(0x48, 0x8D, 0x3D); Rip(fErr); E(0x31, 0xC0); Call(PRINTF);
E(0xBF, 1, 0, 0, 0); Call(EXIT);
foreach (var (at, l) in fix) BinaryPrimitives.WriteInt32LittleEndian(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(c).Slice(at, 4), labels[l] - (at + 4));
c.ToArray().CopyTo(f, codeAt);
int rxEnd = codeAt + c.Count;
if (rxEnd > 0x1000) throw new Exception("RX segment overflow");

// ---- RW segment: .dynamic, GOT, VkInstanceCreateInfo, instance, count ----
int dyn = 0x1000, d = 0;
void Dyn(ulong tag, ulong val) { U64(dyn + d, tag); U64(dyn + d + 8, val); d += 16; }
Dyn(1, (ulong)libcName);            // DT_NEEDED libc.so.6 (glibc >= 2.34 carries dlopen/dlsym)
Dyn(4, V(hashAt)); Dyn(5, V(strtab)); Dyn(6, V(symtab)); Dyn(10, (ulong)dynstr.Count); Dyn(11, 24);
Dyn(7, V(relaAt)); Dyn(8, (ulong)rela.Length); Dyn(9, 24);
Dyn(0, 0);
U32(0x1000 + iciOff, 1);            // VkInstanceCreateInfo.sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO, rest zero

// ---- ELF header and program headers ----
f[0] = 0x7F; f[1] = (byte)'E'; f[2] = (byte)'L'; f[3] = (byte)'F'; f[4] = 2; f[5] = 1; f[6] = 1;
U16(16, 2); U16(18, 0x3E); U32(20, 1); U64(24, V(codeAt)); U64(32, 0x40); U64(40, 0);
U16(52, 64); U16(54, 56); U16(56, 6); U16(58, 64); U16(60, 0); U16(62, 0);
int ph = 0x40;
void Ph(uint type, uint flags, ulong off, ulong va, ulong sz, ulong align)
{ U32(ph, type); U32(ph + 4, flags); U64(ph + 8, off); U64(ph + 16, va); U64(ph + 24, va); U64(ph + 32, sz); U64(ph + 40, sz); U64(ph + 48, align); ph += 56; }
Ph(6, 4, 0x40, V(0x40), 6 * 56, 8);                          // PT_PHDR
Ph(3, 4, (ulong)interp, V(interp), (ulong)interpLen, 1);    // PT_INTERP
Ph(1, 5, 0, Base, 0x1000, 0x1000);                          // PT_LOAD R+X
Ph(1, 6, 0x1000, RwBase, 0x200, 0x1000);                    // PT_LOAD R+W
Ph(2, 6, 0x1000, RwBase, (ulong)d, 8);                      // PT_DYNAMIC
Ph(0x6474E551, 6, 0, 0, 0, 16);                             // PT_GNU_STACK (non-executable stack)

string outPath = Path.Combine(args.Length > 0 ? args[0] : AppContext.BaseDirectory, "puck-elf-stub");
File.WriteAllBytes(outPath, f);
Console.WriteLine($"wrote {outPath} bytes={f.Length} code_bytes={c.Count} imports={string.Join(",", imports)} relocs={imports.Length} (R_X86_64_GLOB_DAT)");
