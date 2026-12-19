using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Runnable fixture images (spec/image.md, "Vectors"), hand-assembled x86-64 in the Puck ABI.</summary>
public static class Images {
    /// <summary>A stand-in interface hash: the interface's format is the compiler's (spec/plan.md §1).</summary>
    public static Digest Interface(string module) => Digest.Of(Encoding.ASCII.GetBytes($"puck-interface-fixture {module}"));
    public static Digest Key(string module) => Digest.Of(Encoding.ASCII.GetBytes($"puck-build-key-fixture {module}"));

    public static readonly Signature RunSig = Signature.Puck(AbiType.U32, AbiType.Ptr, AbiType.Ptr, AbiType.Ptr);
    public static readonly Signature AnswerSig = Signature.Puck(AbiType.U32);

    static byte[] Disp(int target, int nextIp) => BitConverter.GetBytes(target - nextIp);

    /// <summary>UNWIND_INFO for 'push rbp; mov rbp, rsp': version 1, prolog 4 bytes, one code (PUSH_NONVOL rbp at 1).</summary>
    static readonly byte[] PushRbpUnwind = [0x01, 0x04, 0x01, 0x00, 0x01, 0x50, 0x00, 0x00];

    static byte[] Const(byte[] data, int infoAt, int rowsAt, uint end) {
        var c = new byte[rowsAt + 12];
        data.CopyTo(c, 0);
        PushRbpUnwind.CopyTo(c, infoAt);
        BitConverter.GetBytes(0u).CopyTo(c, rowsAt);
        BitConverter.GetBytes(end).CopyTo(c, rowsAt + 4);
        BitConverter.GetBytes((uint)(Pkm.Page + infoAt)).CopyTo(c, rowsAt + 8);
        return c;
    }

    /// <summary>run(host, arena, boot): host.log("hello, puck", 11); return 0.</summary>
    public static Pkm Hello { get; } = MakeHello();

    static Pkm MakeHello() {
        var msg = Encoding.ASCII.GetBytes("hello, puck");
        var t = new List<byte> {
            0x55,                         // 0  push rbp
            0x48, 0x89, 0xE5,             // 1  mov rbp, rsp
            0x48, 0x89, 0xF8,             // 4  mov rax, rdi          (host)
            0x48, 0x8D, 0x3D,             // 7  lea rdi, [rip + msg]
        };
        t.AddRange(Disp(Pkm.Page, 14));   //    msg is const's first byte, at RVA 4096
        t.Add(0xBE); t.AddRange(BitConverter.GetBytes(msg.Length)); // 14 mov esi, 11
        t.AddRange([0xFF, 0x50, (byte)HostTable.Offset(0)]);        // 19 call [rax + 48]   (host.log)
        t.AddRange([0x31, 0xC0]);         // 22 xor eax, eax
        t.AddRange([0x5D, 0xC3]);         // 24 pop rbp; ret
        var text = t.ToArray();
        var cnst = Const(msg, 12, 20, (uint)text.Length);
        return new Pkm(Interface("hello"), Key("hello"), text, cnst, Seq<PkmImport>.Empty,
            new PkmExport[] { new(0, 0, (uint)text.Length, RunSig.Hash) }, Pkm.Page + 20, 1);
    }

    /// <summary>answer(): return 42 (a leaf: no frame, no unwind row).</summary>
    public static Pkm Answer { get; } = new(Interface("answer"), Key("answer"),
        [0xB8, 0x2A, 0x00, 0x00, 0x00, 0xC3], [], Seq<PkmImport>.Empty,
        new PkmExport[] { new(0, 0, 6, AnswerSig.Hash) }, 0, 0);

    /// <summary>call(): return answer() + 1000, through import slot 0 and a const.</summary>
    public static Pkm Caller { get; } = MakeCaller();

    static Pkm MakeCaller() {
        var bindRva = 2 * Pkm.Page;      // text and const are one page each
        var t = new List<byte> { 0x55, 0x48, 0x89, 0xE5 };          // 0  push rbp; mov rbp, rsp
        t.AddRange([0xFF, 0x15]); t.AddRange(Disp(bindRva, 10));    // 4  call [rip + slot 0]
        t.AddRange([0x03, 0x05]); t.AddRange(Disp(Pkm.Page, 16));   // 10 add eax, [rip + const]
        t.AddRange([0x5D, 0xC3]);                                   // 16 pop rbp; ret
        var text = t.ToArray();
        var cnst = Const(BitConverter.GetBytes(1000), 8, 16, (uint)text.Length);
        return new Pkm(Interface("caller"), Key("caller"), text, cnst,
            new[] { PkmImport.Function(Interface("answer"), AnswerSig.Hash, 0) },
            new PkmExport[] { new(0, 0, (uint)text.Length, AnswerSig.Hash) }, Pkm.Page + 16, 1);
    }
}

public static partial class VectorFiles {
    static IEnumerable<(string, string)> ReadImage(byte[] bytes) {
        var p = Pkm.Decode(bytes);
        Assert.Bytes(bytes, p.Encode(), "image re-encoded");
        yield return V("interface", p.Interface);
        yield return V("text-size", p.Text.Length);
        yield return V("const-rva", p.ConstRva);
        yield return V("binding-rva", p.BindingRva);
        yield return V("extent", p.Extent);
        yield return V("imports", string.Join(' ', p.Imports.Select(i => i.Kind == ImportKind.DataCell ? "cell" : $"{i.Interface.ToString()[..8]}#{i.Ordinal}")));
        yield return V("exports", string.Join(' ', p.Exports.Select(e => $"#{e.Ordinal}@{e.Offset}+{e.Size}")));
        yield return V("unwind", string.Join(' ', p.Unwind().Select(u => $"{u.Begin}-{u.End}:{u.Info}")));
    }

    static partial void RegisterImage() {
        Reader("image", ReadImage);
        Source(ImageVectors);
    }

    static IEnumerable<Vector> ImageVectors() {
        const string D = "image";
        var hello = Images.Hello.Encode();
        yield return Accepted(D, "hello", hello, "slice step 1's image: export 0 is run(host, arena, boot), which calls host.log(\"hello, puck\", 11) and returns 0", ReadImage);
        yield return Accepted(D, "answer", Images.Answer.Encode(), "a leaf export returning 42 (mov eax, 42; ret)", ReadImage);
        var caller = Images.Caller.Encode();
        yield return Accepted(D, "caller", caller, "imports answer's export 0 into slot 0 and returns its result + 1000 (call [rip+slot]; add eax, [rip+const])", ReadImage);
        var withCell = Images.Answer with { Imports = new[] { PkmImport.Cell() } };
        yield return Accepted(D, "answer-cell", withCell.Encode(), "answer with one data-cell import: slot 0 will hold a stub-owned 64-byte cell", ReadImage);

        // hello: header 0..128, no imports, export 0 at 128..176, text at 176.
        yield return Refused(D, "refuse-magic", hello, b => b[0] = (byte)'Q', "PKM02", "an image whose magic starts with Q", "byte 0 is 'Q'");
        yield return RefusedBytes(D, "refuse-truncated", hello[..100], "PKM01", "hello cut inside its header", "only the first 100 bytes");
        yield return RefusedBytes(D, "refuse-short-magic", hello[..7], "PKM01", "hello cut before the version", "only the first seven bytes");
        yield return RefusedBytes(D, "refuse-short-bad-magic", [(byte)'Q', .. hello[1..64]], "PKM02", "hello cut inside its header, its magic starting with Q: the magic is read first", "64 bytes, byte 0 'Q'");
        yield return Refused(D, "refuse-target", hello, b => PutU32(b, 16, 2), "PKM03", "target 2, which no image has", "the u32 at 16 is 2");
        yield return Refused(D, "refuse-const-rva", hello, b => PutU32(b, 92, 8192), "PKM04", "const placed two pages past text", "the u32 at 92 (const RVA) is 8192");
        yield return Refused(D, "refuse-ordinal", hello, b => PutU32(b, 128, 1), "PKM05", "export 0 numbered 1", "the u32 at 128 (export 0's ordinal) is 1");
        yield return Refused(D, "refuse-export-offset", hello, b => PutU32(b, 136, 4), "PKM06", "export 0 at text offset 4, not 16-aligned", "the u32 at 136 (export 0's offset) is 4");
        var callerHeader = 128;
        yield return Refused(D, "refuse-import-kind", caller, b => PutU32(b, callerHeader + 64, 4), "PKM07", "caller's import of kind 4", $"the u32 at {callerHeader + 64} (import 0's kind) is 4");
        yield return Refused(D, "refuse-cell-names", caller, b => PutU32(b, callerHeader + 64, 2), "PKM08", "caller's import made a data cell while it still names an interface", $"the u32 at {callerHeader + 64} is 2 and the interface is not zero");
        yield return Refused(D, "refuse-unwind", hello, b => PutU32(b, 116, 2), "PKM09", "hello claims two unwind rows where const holds one", "the u32 at 116 (unwind count) is 2");
        yield return Refused(D, "refuse-reserved", hello, b => b[121] = 1, "PKM10", "a reserved header byte set", "byte 121 is 1");
        yield return RefusedBytes(D, "refuse-trailing", [.. hello, 0, 0, 0, 0], "PKM11", "hello with four bytes after const", "four zero bytes appended");
        var huge = Images.Answer with { Const = [] };
        var hugeBytes = huge.Encode();
        PutU32(hugeBytes, 88, 0x7FFFF000);     // text size near 2^31
        PutU32(hugeBytes, 92, 0x7FFFF000);
        PutU32(hugeBytes, 100, 0x7FFFF000);
        yield return RefusedBytes(D, "refuse-extent", hugeBytes, "PKM12", "an image whose text would extend to 2^31 - 4096", "text size, const RVA and binding RVA 0x7ffff000 (the bytes then end early, but the extent is checked first)");
        yield return Refused(D, "refuse-import-extent", hello, b => PutU32(b, 104, uint.MaxValue), "PKM12", "the binding slots alone exceed the image extent", "import count 0xffffffff");
    }
}
