using System.Buffers.Binary;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Types and constants that one module exports and others name (spec/lang.md §10): a reference keeps its type across
/// modules, an importer depends on exactly what the interface says, and two images that disagree are never bound.
/// </summary>
public static unsafe class TypeLaws {
    /// <summary>A module of types alone, as the generated Vulkan structures will be.</summary>
    const string Vk = """
        module Vk
        export const semaphore_submit: i32 = 1000314005
        export const most: u32 = 3
        export const sizes: [u16; 3] = (4, 8, 300)
        const secret: u32 = 7
        struct Inside { a: u32 }
        export struct Semaphore { kind: i32 next: ptr semaphore: u64 value: u64 stages: u64 device: u32 }
        export struct Submit { kind: i32 next: ptr flags: u32 waits: [Semaphore; most] signal: Semaphore }
        """;

    const string Queue = """
        module Queue
        import Vk
        export fn signals(submit: &Vk.Submit, value: u64) -> u64 {
          submit.signal.kind = Vk.semaphore_submit
          submit.signal.value = value
          return size(Vk.Submit)
        }
        """;

    const string Drawing = """
        module Drawing
        import Queue
        import Vk
        struct Frame { number: u64 submit: Vk.Submit }
        export fn draw(frame: &Frame, at: u32) -> u64 {
          frame.number = u64(Vk.sizes[min(at, 2)])
          for i in 0..Vk.most { fill(&frame.submit.waits[i], i) }
          return Queue.signals(&frame.submit, 99)
        }
        fn fill(wait: &Vk.Semaphore, i: u32) { wait.value = u64(i) + 10 }
        export fn raw(p: ptr) -> u64 { return Vk.Semaphore(p).value }
        """;

    static Compiled Compile(Session session, bool compose, params string[] sources) =>
        session.Compile([.. sources.Select((s, i) => new Source($"s{i}.puck", s))], compose);

    static Compiled Good(params string[] sources) {
        var c = Compile(new Session(), sources.Any(s => s.Contains("\nnode ", StringComparison.Ordinal) || s.Contains("\nworld ", StringComparison.Ordinal)), sources);
        Assert.True(c.Succeeded, $"the sources compile:\n{string.Join("\n", c.Diagnostics)}");
        return c;
    }

    static string Codes(params string[] sources) => string.Join(' ', Compile(new Session(), false, sources).Diagnostics.Select(d => d.Code));

    /// <summary>Two modules that import a third: its structs in a parameter, over an address, in a member, in size, and its constants.</summary>
    [Law("types/across")]
    public static void Across() {
        var c = Good(Vk, Queue, Drawing);
        using var code = new ProductLaws.Mapping(Plans.Slice with { Code = new CodeEntry[] {
            new(c.Modules["Queue"].Image, Seq<CodeSlot>.Empty), new(c.Modules["Drawing"].Image, new[] { new CodeSlot(0, 0) }),
        } }, ProductLaws.Objects(c));
        // Frame: number 0, submit 8: kind, next 8, flags 16, waits 24 + i × 48, signal 168 (spec/layout.md §2: C's own rule for these).
        var frame = stackalloc byte[256];
        new Span<byte>(frame, 256).Clear();
        Assert.Equal(216L, Enter(code.Export(1, 0), (nint)frame, 2), "size(Vk.Submit)");
        long At(int offset) => *(long*)(frame + offset);
        Assert.Equal((300L, 10L, 11L, 12L), (At(0), At(8 + 24 + 24), At(8 + 24 + 48 + 24), At(8 + 24 + 96 + 24)), "the table's element and each wait's value");
        Assert.Equal((1000314005, 99L), (*(int*)(frame + 8 + 168), At(8 + 168 + 24)), "the signal's kind and value, written by the other module");
        Assert.Equal(99L, Enter(code.Export(1, 1), (nint)(frame + 8 + 168)), "a struct of another module over an address");
    }

    static readonly Shared<Native> Door = new("the door into Puck code of TypeLaws", () => Native.Load(
        "module t\n\nfn @call(%f: ptr, %a: ptr, %b: u32) -> (u64) effect node {\n  %r = callptr puck %f(%a, %b) -> (u64)\n  return %r\n}\n", ["call"]));
    static long Enter(nint f, nint a, long b = 0) => Door.Value.Call("call", f, a, b);

    /// <summary>Doubling a shared block and the code filling it must not build four times as many layouts.</summary>
    [Law("types/shared-block")]
    public static void SharedBlock() {
        static long Checked(int count) {
            var names = Enumerable.Range(0, count).Select(i => $"f{i}").ToArray();
            var block = Good($"module Shared\nexport struct Block {{ {string.Join(' ', names.Select(n => n + ": u64"))} }}");
            var imports = new Dictionary<string, ModuleInterface> { ["Shared"] = block.Modules["Shared"].Interface };
            var source = new Source("fill.puck", $"module Draw\nimport Shared\nexport fn fill(p: &Shared.Block) {{\n{string.Concat(names.Select(n => $"p.{n} = 1\n"))}}}");
            var d = new Diagnostics();
            var module = Compiler.Parser.Parse(source, d).Root.Nodes.Single();
            var start = GC.GetAllocatedBytesForCurrentThread();
            Checker.Check(module, d, imports);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.True(!d.Any, string.Join("\n", d.All));
            return bytes;
        }
        Checked(4);
        var (half, full) = (Checked(100), Checked(200));
        Assert.True(full < 3 * half, $"checking 100 members allocated {half} bytes, 200 took {full}");
    }

    /// <summary>A type is the checker's: another module's costs what one written here does, and a member what its offset does.</summary>
    [Law("types/cost-nothing")]
    public static void CostNothing() {
        var c = Good(Vk, Queue);
        var own = Good(Queue.Replace("import Vk\n", Vk[Vk.IndexOf("export const", StringComparison.Ordinal)..].Replace("export ", "", StringComparison.Ordinal) + "\n", StringComparison.Ordinal).Replace("Vk.", "", StringComparison.Ordinal));
        static string Code(Compiled x) => Printer.Print(Inliner.Run(x.Modules["Queue"].Pir!, ["signals"]));
        Assert.Equal(Code(own), Code(c), "the code of the module and of one that declares the same itself");
        var byHand = Good("module Queue\nexport fn signals(submit: ptr, value: u64) -> u64 {\n  store(u64, submit + 24, value)\n  return load(u64, submit + 24)\n}\n");
        var typed = Good(Vk, "module Queue\nimport Vk\nexport fn signals(submit: &Vk.Semaphore, value: u64) -> u64 {\n  submit.value = value\n  return submit.value\n}\n");
        Assert.Equal(Code(byHand), Code(typed), "and of one with offsets placed by hand");
        Assert.Equal("fn(ptr,u64)->u64", c.Modules["Queue"].Interface.Exports[0].Signature.Text, "a reference is one address");
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    static int Take(byte* buffer, byte* memory) => memory - buffer == 56 ? -4 : 0;

    /// <summary>Vulkan's C layout and the call through a function pointer, including the signed return code.</summary>
    [Law("types/foreign")]
    public static void Foreign() {
        var c = Good("""
            module Vk
            export enum StructureType: i32 { buffer = 12 memory = 1000060000 }
            export enum SharingMode: i32 { exclusive = 0 concurrent = 1 }
            export set BufferCreate: u32 { sparseBinding = 1 sparseResidency = 2 }
            export set BufferUsage: u32 { transfer = 2 storage = 32 }
            export set MemoryAllocate: u32 { deviceMask = 1 deviceAddress = 2 }
            export struct BufferCreateInfo {
              sType: StructureType pNext: ptr flags: BufferCreate size: u64 usage: BufferUsage
              sharingMode: SharingMode queueFamilyIndexCount: u32 pQueueFamilyIndices: ptr
            }
            export struct MemoryAllocateFlagsInfo {
              sType: StructureType pNext: ptr flags: MemoryAllocate deviceMask: u32
            }
            export enum Result: i32 { success = 0 lost = -4 }

            module Buffers
            import Vk
            foreign c { fn take(b: &Vk.BufferCreateInfo, m: &Vk.MemoryAllocateFlagsInfo) -> Vk.Result }
            fn fill(b: &Vk.BufferCreateInfo, m: &Vk.MemoryAllocateFlagsInfo) {
              b.sType = Vk.StructureType.buffer
              b.pNext = ptr(u64(0x12345678))
              b.flags = Vk.BufferCreate.sparseBinding | Vk.BufferCreate.sparseResidency
              b.size = 0x1122334455667788
              b.usage = Vk.BufferUsage.transfer | Vk.BufferUsage.storage
              b.sharingMode = Vk.SharingMode.concurrent
              b.queueFamilyIndexCount = 2
              b.pQueueFamilyIndices = ptr(u64(0x445566))
              m.sType = Vk.StructureType.memory
              m.pNext = ptr(u64(0x76543210))
              m.flags = Vk.MemoryAllocate.deviceMask | Vk.MemoryAllocate.deviceAddress
              m.deviceMask = 5
            }
            export fn go(f: ptr, p: ptr) -> bool {
              let q = p + size(Vk.BufferCreateInfo)
              fill(&Vk.BufferCreateInfo(p), &Vk.MemoryAllocateFlagsInfo(q))
              return take(f, &Vk.BufferCreateInfo(p), &Vk.MemoryAllocateFlagsInfo(q)) == Vk.Result.lost
            }
            """);
        using var native = Native.Load(c.Modules["Buffers"].Pir!, ["go"]);
        using var block = new Room(128);
        Assert.Equal(1L, native.Call("go", (nint)(delegate* unmanaged<byte*, byte*, int>)&Take, (long)block) & 1, "the second structure follows the first and the result has its name");
        // Clang 19 x86-64 .rdata for the same two initializers in vulkan_core.h 1.4.363.1, including padding.
        var bytes = Convert.FromHexString("0c00000000000000785634120000000003000000000000008877665544332211" +
            "22000000010000000200000000000000665544000000000060b49b3b0000000010325476000000000300000005000000");
        Assert.Bytes(bytes, block.Span[..bytes.Length], "VkBufferCreateInfo and VkMemoryAllocateFlagsInfo");
    }

    /// <summary>The wrong struct is refused where it is passed, and a reference to a struct that is not exported is an address to callers.</summary>
    [Law("types/wrong-struct")]
    public static void WrongStruct() {
        var wrong = Drawing.Replace("Queue.signals(&frame.submit, 99)", "Queue.signals(&frame.submit.signal, 99)", StringComparison.Ordinal);
        var c = Compile(new Session(), false, Vk, Queue, wrong);
        Assert.Equal("T001 this is &Vk.Semaphore, and &Vk.Submit is needed here", string.Join("\n", c.Diagnostics.Select(d => $"{d.Code} {d.Problem}")), "another struct of the same module");
        var address = Compile(new Session(), false, Vk, Queue, Drawing.Replace("Queue.signals(&frame.submit, 99)", "Queue.signals(address(frame.submit), 99)", StringComparison.Ordinal));
        Assert.Equal("T001", string.Join(' ', address.Diagnostics.Select(d => d.Code)), "an address says no type");
        var mended = Diagnostics.Apply(address.Diagnostics[0].Source, address.Diagnostics, false);
        Assert.True(mended.Contains("Queue.signals(&Vk.Submit(address(frame.submit)), 99)", StringComparison.Ordinal), $"and the fix says what lies there: {mended}");
        Good(Vk, Queue, mended);
        // The frame is Drawing's own: its callers hold an address, and no layout of it reaches them.
        Good(Vk, Queue, Drawing, "module User\nimport Drawing\nexport fn go(p: ptr) -> u64 { return Drawing.draw(p, 1) }\n");
        // Two modules may each have a struct of one name: they are two types.
        Assert.Equal("T001", Codes("module A\nexport struct P { x: u32 }\nexport fn f(p: &P) { p.x = 1 }\n", "module B\nexport struct P { x: u32 }\n", "module C\nimport A\nimport B\nexport fn g(p: &B.P) { A.f(&p) }\n"), "equal members under two modules' names");
    }

    /// <summary>What comes through a module that names a third's types: they stay the third's.</summary>
    [Law("types/through-a-module")]
    public static void Through() {
        const string box = "module Box\nimport Vk\nexport struct Pair { first: Vk.Semaphore second: Vk.Semaphore }\n";
        const string user = """
            module User
            import Box
            import Queue
            export fn go(p: &Box.Pair, all: ptr) -> u64 {
              p.second.value = p.first.value
              p.second = p.first
              return Queue.value(&p.second)
            }
            """;
        Good(Vk, "module Queue\nimport Vk\nexport fn value(s: &Vk.Semaphore) -> u64 { return s.value }\n", box, user);
    }

    // ---- what rebuilds what (spec/plan.md §1)

    [Law("types/rebuilds")]
    public static void Rebuilds() {
        var session = new Session();
        // Above calls Drawing, none of whose exports names a type of Vk's, so nothing of Vk reaches it.
        const string apart = "module Apart\nexport fn one() -> u32 { return 1 }\n", above = "module Above\nimport Drawing\nexport fn go(p: ptr) -> u64 { return Drawing.draw(p, 1) }\n";
        const string beside = "module Beside\nimport Queue\nexport fn go() -> u32 { return 2 }\n";
        string Rebuilt(string vk, string what) {
            var c = Compile(session, false, vk, Queue, Drawing, apart, above, beside);
            Assert.True(c.Succeeded, $"{what}:\n{string.Join("\n", c.Diagnostics)}");
            return string.Join(' ', c.Rebuilt.Order(StringComparer.Ordinal));
        }
        Assert.Equal("Above Apart Beside Drawing Queue Vk", Rebuilt(Vk, "the first build"), "the first build");
        Assert.Equal("", Rebuilt(Vk, "nothing"), "nothing changed");
        Assert.Equal("Vk", Rebuilt(Vk.Replace("secret: u32 = 7", "secret: u32 = 8", StringComparison.Ordinal), "a constant of its own"), "a constant that is not exported rebuilds no importer");
        Assert.Equal("Vk", Rebuilt(Vk.Replace("Inside { a: u32 }", "Inside { a: u32 b: u64 }", StringComparison.Ordinal), "a struct of its own"), "nor does a struct that is not exported");
        Assert.Equal("Vk", Rebuilt(Vk.Replace("export const most: u32 = 3\nexport const sizes: [u16; 3] = (4, 8, 300)", "export const sizes: [u16; 3] = (4, 8, 300)\nexport const most: u32 = 3", StringComparison.Ordinal), "an order"), "nor the order things are declared in");
        // Queue's export names Submit, so what it passes changed: Beside, which imports Queue, is built again and Above is not.
        Assert.Equal("Beside Drawing Queue Vk", Rebuilt(Vk.Replace("flags: u32 waits", "flags: u64 waits", StringComparison.Ordinal), "a member's type"), "an exported struct's layout");
        Assert.Equal("Drawing Queue Vk", Rebuilt(Vk.Replace("(4, 8, 300)", "(4, 8, 301)", StringComparison.Ordinal), "a table's value"), "a constant table's value");
        Assert.Equal("Drawing Queue Vk", Rebuilt(Vk.Replace("1000314005", "1000314006", StringComparison.Ordinal), "a value"), "a constant's value");
    }

    /// <summary>The interface product reads back whole, so whoever has it checks an importer as one who has the source does.</summary>
    [Law("types/interface")]
    public static void Interface() {
        var c = Good(Vk, Queue, "module Kinds\nimport Vk\nexport enum Kind: i16 { none = 0 lost = -4 from gone retired former = 9 }\nexport set Bits: u64 { a = 1 b = 2 }\nexport struct Row { kind: Kind bits: [Bits; 2] at: vec2 stick: Stick wait: Vk.Semaphore retired left }\nexport const first: Kind = Kind.lost\nexport fn f(r: &Row, k: Kind) -> Bits { return r.bits[0] }\n");
        foreach (var m in c.Modules.Values) {
            var read = ModuleInterface.Decode(m.Bytes[m.Interface.Hash]);
            Assert.Equal(m.Interface.Hash, read.Hash, $"{m.Name}'s interface reads back");
            Assert.True(read.Exports.Equals(m.Interface.Exports) && read.Types.Equals(m.Interface.Types) && read.Constants.Equals(m.Interface.Constants), $"{m.Name}'s exports, types and constants read back equal");
        }
        Assert.Equal("Semaphore Submit", string.Join(' ', c.Modules["Vk"].Interface.Types.Select(t => ((Ty.Record)t).Name)), "what is not exported is not in it");
    }

    /// <summary>Views and results that may not be there read back as they were: what they hold, whether they write, and the length a type says.</summary>
    [Law("types/interface-of-views")]
    public static void InterfaceOfViews() {
        var c = Good("module Seen\nexport struct Cursor { rest: [u8] to: &[u16] }\nexport fn a(v: [u8]) -> u64 { return length(v) }\nexport fn b(v: &[u8]) -> u64 { return length(v) }\nexport fn c(v: [u8; 8]) -> u64 { return length(v) }\nexport fn d(v: [u8; 4294967295]) -> u64 { return length(v) }\nexport fn e(v: [u16]) -> [u16]? { return none }\nexport fn f(v: [u16]) -> [u16] { return v }\nexport fn g(v: [u16]) -> u16? { return none }\nexport fn h(v: [u16]) -> u16 { return 0 }\nexport fn i(r: &Cursor) -> u64 { return length(r.rest) }\n");
        var m = c.Modules["Seen"];
        var read = ModuleInterface.Decode(m.Bytes[m.Interface.Hash]);
        Assert.Equal(m.Interface.Hash, read.Hash, "the interface reads back");
        Assert.True(read.Exports.Equals(m.Interface.Exports) && read.Types.Equals(m.Interface.Types), "its exports and types read back equal");
        Assert.Equal("a:[u8]->u64 b:&[u8]->u64 c:[u8; 8]->u64 d:[u8; 4294967295]->u64 e:[u16]->[u16]? f:[u16]->[u16] g:[u16]->u16? h:[u16]->u16 i:&Seen.Cursor->u64", string.Join(' ', read.Exports.Select(e => $"{e.Name}:{string.Join(',', e.Parameters)}->{e.Result}")), "each type says itself");
        Assert.Equal("fn(ptr,u64)->u64 fn(ptr)->u64 fn(ptr,u64)->ptr,u64 fn(ptr,u64)->u16,bool", string.Join(' ', new[] { "b", "c", "e", "g" }.Select(n => read.Exports.First(e => e.Name == n).Signature.Text)), "what an image's records hash (spec/abi.md §1, §4)");
    }

    // ---- images that disagree (spec/image.md §5)

    /// <summary>Binds one compile's image to another's, by the stub's own map and by its C# model: what the stub says, 0 or the number of a PKM code.</summary>
    static uint Bound(StubCode stub, StoreDirectory store, Compiled importer, string from, Pkm target) {
        var slots = importer.Modules[from].Code!.Imports.Select(i => new CodeSlot(1, i.Ordinal)).ToArray();
        var name = store.Put(target.Encode());
        var plan = Plans.Slice with { Code = new CodeEntry[] { new(importer.Modules[from].Image, slots), new(name, Seq<CodeSlot>.Empty) } };
        store.Put(importer.Products);
        var bytes = plan.Encode();
        (uint Refusal, nint Mapping) said;
        fixed (byte* p = bytes) {
            said = stub.Map((nint)p);
        }
        if (said.Refusal == 0) {
            stub.Unmap(said.Mapping);
        }
        var objects = ProductLaws.Objects(importer);
        var model = 0u;
        try {
            Formats.Binding.Check(plan, d => d == name ? target : Pkm.Decode(objects(d)));
        } catch (Refusal r) {
            model = uint.Parse(r.Code[3..], System.Globalization.CultureInfo.InvariantCulture);
        }
        Assert.Equal(model, said.Refusal, $"the stub's map and its model on {from} bound to {name}");
        return said.Refusal;
    }

    /// <summary>
    /// A module compiled against an old interface: its image names that interface, and the stub binds it to no image of
    /// another, though the struct that changed is a third module's and every signature is still the same addresses.
    /// </summary>
    [Law("types/old-interface")]
    public static void OldInterface() {
        using var store = new StoreDirectory();
        using var stub = new StubCode(store.Path, 16 << 20);
        uint Binds(Compiled importer, string from, Compiled target, string to) => Bound(stub, store, importer, from, target.Modules[to].Code!);
        var grown = Vk.Replace("flags: u32 waits", "flags: u64 more: u64 waits", StringComparison.Ordinal);
        var (old, next) = (Good(Vk, Queue, Drawing), Good(grown, Queue, Drawing));
        Assert.Equal((0u, 0u), (Binds(old, "Drawing", old, "Queue"), Binds(next, "Drawing", next, "Queue")), "images of one build");
        Assert.Equal(old.Modules["Queue"].Code!.Exports[0].Signature, next.Modules["Queue"].Code!.Exports[0].Signature, "the signature alone cannot tell");
        Assert.Equal(22u, Binds(old, "Drawing", next, "Queue"), "an importer built before the struct grew");
        Assert.Equal(22u, Binds(next, "Drawing", old, "Queue"), "an importer built after it");
        var queue = old.Modules["Queue"].Code!;
        var wrong = queue with { Exports = new[] { queue.Exports[0] with { Signature = Signature.Puck(AbiType.U64).Hash } } };
        Assert.Equal(23u, Bound(stub, store, old, "Drawing", wrong), "same interface but the wrong ABI signature");
        var privateEdit = Good(Vk.Replace("secret: u32 = 7", "secret: u32 = 9", StringComparison.Ordinal), Queue, Drawing);
        Assert.Equal(0u, Binds(old, "Drawing", privateEdit, "Queue"), "a private edit leaves the binding intact");
        // A struct inside the struct, of a module that neither image calls, and a name of an enum as well.
        const string top = "module Top\nimport Vk\nexport struct Box { one: Vk.Semaphore }\n", keeps = "module Keeps\nimport Top\nexport fn keep(b: &Top.Box) { b.one.value = 1 }\n", uses = "module Uses\nimport Top\nimport Keeps\nexport fn use(b: &Top.Box) { Keeps.keep(&b) }\n";
        var (one, two) = (Good(Vk, top, keeps, uses), Good(Vk.Replace("value: u64 stages", "value: u32 stages", StringComparison.Ordinal), top, keeps, uses));
        Assert.Equal((0u, 22u), (Binds(one, "Uses", one, "Keeps"), Binds(one, "Uses", two, "Keeps")), "a struct two modules away");
        const string kind = "module Kinds\nexport enum Kind: u32 { a = 1 b = 2 }\n", gives = "module Gives\nimport Kinds\nexport fn give() -> Kinds.Kind { return Kinds.Kind.b }\n", takes = "module Takes\nimport Gives\nimport Kinds\nexport fn take() -> bool { return Gives.give() == Kinds.Kind.b }\n";
        var (a, b) = (Good(kind, gives, takes), Good(kind.Replace("b = 2", "b = 3", StringComparison.Ordinal), gives, takes));
        Assert.Equal((0u, 22u), (Binds(a, "Takes", a, "Gives"), Binds(a, "Takes", b, "Gives")), "an enum's name with another number");
    }

    // ---- what is refused

    [Law("types/cycle")]
    public static void Cycle() {
        const string a = "module A\nimport B\nexport struct Left { other: ptr right: B.Right }\n", b = "module B\nimport A\nexport struct Right { left: A.Left }\n";
        var c = Compile(new Session(), false, a, b);
        Assert.True(c.Diagnostics.Any(d => d.Code == "N013"), $"two modules whose structs hold each other:\n{string.Join("\n", c.Diagnostics)}");
        Assert.True(Codes(a.Replace("import B", "import C", StringComparison.Ordinal).Replace("B.Right", "C.Mid", StringComparison.Ordinal), b, "module C\nimport B\nexport struct Mid { right: B.Right }\n").Contains("N013", StringComparison.Ordinal), "and three in a ring");
    }

    /// <summary>A module that did not check is told of once: what names its types says nothing more.</summary>
    [Law("types/broken-import")]
    public static void BrokenImport() {
        const string passes = "module Passes\nimport Vk\nimport Queue\nexport fn go(s: &Vk.Submit) -> u64 { return Queue.signals(&s, 1) }\n";
        Good(Vk, Queue, passes);
        var c = Compile(new Session(), false, Vk.Replace("value: u64 stages", "value: u46 stages", StringComparison.Ordinal), Queue, Drawing, passes);
        Assert.Equal("N001 s0.puck", string.Join(' ', c.Diagnostics.Select(d => $"{d.Code} {d.Source.Path}")), "only the module with the slip is refused");
        // An assignment through one of its types too, to a member of a struct over an address or of one held in another, and to an array's element.
        const string writes = "module Writes\nimport Vk\nstruct Call { submit: Vk.Submit }\nexport fn go(p: ptr, i: u32) {\n  Vk.Submit(p).flags = 1\n  Vk.Submit(p).waits[0].value = 2\n  Call(p).submit.flags = 3\n  fill(&Call(p))\n}\nfn fill(c: &Call) { c.submit.signal.value = 4 }\n";
        Good(Vk, writes);
        var w = Compile(new Session(), false, Vk.Replace("value: u64 stages", "value: u46 stages", StringComparison.Ordinal), writes);
        Assert.Equal("N001 s0.puck", string.Join(' ', w.Diagnostics.Select(d => $"{d.Code} {d.Source.Path}")), "and what it assigns through its types is not refused");
    }

    /// <summary>A declared interface is its functions alone, so what implements one exports no type or constant.</summary>
    [Law("types/implementation-exports-functions")]
    public static void Implementation() => Assert.True(Codes("interface Clock { fn now() -> u64 cost { operations 64, stack 1 KiB } }", "module Mine implements Clock\nexport const rate: u32 = 60\nexport fn now() -> u64 { return 1 }\n")
        .Contains("N014", StringComparison.Ordinal), "a constant beside the interface's functions");

    /// <summary>A program holds one copy of a table its modules share, and the same bytes as ever where no module imports one.</summary>
    [Law("types/linked-table")]
    public static void LinkedTable() {
        var c = Good("module Main\nimport Sizes\nimport Other\nentry(start: ptr) -> u32 { return wrap(Other.sum() + u32(Sizes.all[1]) + u32(load(u8, address(Sizes.all)))) }\n", "module Sizes\nexport const all: [u8; 4] = (3, 5, 7, 9)\n",
            "module Other\nimport Sizes\nexport fn sum() -> u32 {\n  var s: u32 = 0\n  for i in 0..4 { s = wrap(s + u32(Sizes.all[i])) }\n  return s & 255\n}\n");
        var merged = Compiler.X64.Linker.Merge([.. new[] { "Main", "Sizes", "Other" }.Select(m => c.Modules[m].Pir!)]);
        Verifier.Verify(merged);
        Assert.Equal("Sizes.all", string.Join(' ', merged.Tables.Select(t => t.Name)), "one table for the three modules");
        Builder.Executable(c.Modules["Main"], c.Modules, Executables.ExecutablePlatform.Linux);
    }

    // ---- a running node

    const string Shared = """
        module Shared
        export enum Phase: u32 { idle = 0 busy = 1 gone = 2 }
        export struct Row { ticks: u32 phase: Phase tag: [u8; 4] }
        """;

    const string Node = """
        module Keeper
        import Shared
        state { rows: [Shared.Row; 3] = 0 last: Shared.Phase = Shared.Phase.busy }
        export fn run(host: Host, node: &State, boot: ptr) -> u32 {
          node.rows[0].ticks = 1
          return 0
        }
        node Linux {
          os linux
          rate 60
          worlds 1
          retiring 1
          entry Keeper()
          budget { code 16 MiB, gpu 256 MiB, scratch 4 MiB, staging 32 MiB, worlds 64 MiB }
        }
        """;

    static Compiled Running(Session session, params string[] sources) {
        var c = Compile(session, true, sources);
        Assert.True(c.Succeeded, $"it composes:\n{string.Join("\n", c.Diagnostics)}");
        session.Accept(c.Worlds.Single());
        return c;
    }

    /// <summary>A struct the running node's state holds is another module's: an edit there is carried across, or refused where it was made.</summary>
    [Law("types/hot-update")]
    public static void HotUpdate() {
        var session = new Session();
        var first = Running(session, Shared, Node).Worlds.Single();
        Assert.Equal("{rows: [{ticks: u32, phase: enum over u32, tag: [u8; 4]}; 3], last: enum over u32}", first.Layout(first.Plan.Blocks[1].Layout).Root.ToString(), "the state's layout names what it holds");
        var old = Arena.Genesis(first.Plan, first.Layout, Slice.World);
        var at = (int)first.Plan.Blocks[1].Offset;
        for (var i = 0; i < 3; i++) {
            BinaryPrimitives.WriteUInt32LittleEndian(old.AsSpan(at + (12 * i)), 0xFFFFFFF0 + (uint)i);
            old[at + (12 * i) + 4] = (byte)i;
            old[at + (12 * i) + 8] = (byte)(100 + i);
        }
        var wider = Running(session, Shared.Replace("ticks: u32", "ticks: u64", StringComparison.Ordinal), Node);
        Assert.Equal("Keeper Shared", string.Join(' ', wider.Rebuilt.Order(StringComparer.Ordinal)), "both modules are built again");
        var second = wider.Worlds.Single();
        var next = Arena.Migrate(second.Plan.Migrations.Single().Program, old, second.Plan, d => second.Layouts.TryGetValue(d, out var l) ? l : first.Layout(d), Slice.World, 1).AsSpan((int)second.Plan.Blocks[1].Offset);
        for (var i = 0; i < 3; i++) {
            Assert.Equal((0xFFFFFFF0UL + (uint)i, (uint)i, (byte)(100 + i)), (BinaryPrimitives.ReadUInt64LittleEndian(next[(16 * i)..]), BinaryPrimitives.ReadUInt32LittleEndian(next[((16 * i) + 8)..]), next[(16 * i) + 12]), $"row {i}, its ticks widened");
        }
        // Narrower again: nothing derives it, and the refusal stands at the member, in the module that has it.
        var c = Compile(session, true, Shared, Node);
        var d = c.Diagnostics.Single();
        Assert.Equal(("LAY08", "s0.puck", "u32"), (d.Code, d.Source.Path, d.Source.Slice(d.Span)), d.ToString());
        Assert.Equal(0, c.Worlds.Count, "no plan is made, so the node runs on");
        Assert.True(Compile(session, true, Diagnostics.Apply(d.Source, c.Diagnostics), Node).Succeeded, "the fix gives the type back");
        // A member that goes leaves its name behind, as a state's field does (spec/layout.md §5), and a rename says what it was.
        var gone = Compile(session, true, Shared.Replace("ticks: u32", "", StringComparison.Ordinal), Node.Replace("node.rows[0].ticks = 1", "", StringComparison.Ordinal));
        Assert.Equal("LAY07 s0.puck", string.Join(' ', gone.Diagnostics.Select(x => $"{x.Code} {x.Source.Path}")), string.Join("\n", gone.Diagnostics));
        Running(session, Diagnostics.Apply(gone.Diagnostics[0].Source, gone.Diagnostics), Node.Replace("node.rows[0].ticks = 1", "", StringComparison.Ordinal));
        var renamed = Shared.Replace("ticks: u32 phase: Phase tag: [u8; 4]", "state: Phase from phase tag: [u8; 4] retired ticks", StringComparison.Ordinal);
        Running(session, renamed, Node.Replace("node.rows[0].ticks = 1", "", StringComparison.Ordinal));
    }
}
