// Says what is in every vNext library and its PDB, one fact a line, so two machines' builds of one commit compare with diff:
//   dotnet run --project design/probes-identity -c Release -- <vNext directory> <output file>
using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

var root = Path.GetFullPath(args[0]);
var o = new StringBuilder();
void Say(string s) => o.Append(s).Append('\n');
string Hex(ReadOnlySpan<byte> b) => Convert.ToHexStringLower(b);
string Sha(ReadOnlySpan<byte> b) => Hex(SHA256.HashData(b));
foreach (var p in (string[])["Formats", "Pir", "SpirV", "Executables", "Crypto", "Compiler", "Channel", "Laws"]) {
    var dir = Path.Combine(root, "bootstrap", p, "obj", "Release", "net11.0");
    var dll = Directory.GetFiles(dir, "*.dll").Single();
    var image = File.ReadAllBytes(dll);
    var n = Path.GetFileNameWithoutExtension(dll);
    Say($"{n} dll sha256 {Sha(image)} length {image.Length}");
    using var pe = new PEReader(ImmutableArray.Create(image));
    var h = pe.PEHeaders;
    Say($"{n} pe machine {h.CoffHeader.Machine} time {h.CoffHeader.TimeDateStamp:x8} characteristics {h.CoffHeader.Characteristics} checksum {h.PEHeader!.CheckSum:x8} linker {h.PEHeader.MajorLinkerVersion}.{h.PEHeader.MinorLinkerVersion} dll {h.PEHeader.DllCharacteristics} cor {h.CorHeader!.Flags}");
    foreach (var s in h.SectionHeaders) {
        Say($"{n} section {s.Name} {Sha(image.AsSpan(s.PointerToRawData, s.SizeOfRawData))} length {s.SizeOfRawData}");
    }
    foreach (var d in pe.ReadDebugDirectory()) {
        var data = d.DataSize == 0 ? [] : image.AsSpan(d.DataPointer, d.DataSize).ToArray();
        var said = d.Type == DebugDirectoryEntryType.CodeView ? $"{pe.ReadCodeViewDebugDirectoryData(d).Guid} {pe.ReadCodeViewDebugDirectoryData(d).Path}" : Hex(data.AsSpan(0, Math.Min(data.Length, 64)));
        Say($"{n} debug {d.Type} stamp {d.Stamp:x8} version {d.MajorVersion}.{d.MinorVersion} {said}");
    }
    var m = pe.GetMetadataReader();
    var meta = pe.GetMetadata();
    Say($"{n} mvid {m.GetGuid(m.GetModuleDefinition().Mvid)} metadata {Sha(meta.GetContent().AsSpan())} length {meta.Length}");
    foreach (var t in Enum.GetValues<HeapIndex>()) {
        var at = m.GetHeapMetadataOffset(t);
        Say($"{n} heap {t} {Sha(meta.GetContent().AsSpan(at, m.GetHeapSize(t)))} length {m.GetHeapSize(t)}");
    }
    foreach (var a in m.AssemblyReferences) {
        var r = m.GetAssemblyReference(a);
        Say($"{n} reference {m.GetString(r.Name)} {r.Version}");
    }
    var types = m.TypeDefinitions.Select(t => m.GetTypeDefinition(t)).Select(t => $"{m.GetString(t.Namespace)}.{m.GetString(t.Name)}").ToList();
    Say($"{n} types {types.Count} {Sha(Encoding.UTF8.GetBytes(string.Join('\n', types)))}");
    var us = MetadataTokens.UserStringHandle(1);
    for (var c = 0; !us.IsNil; c++, us = m.GetNextHandle(us)) {
        var text = m.GetUserString(us);
        if (text.Contains('\r')) {
            Say($"{n} a string with CR, {c}: {Convert.ToHexStringLower(Encoding.UTF8.GetBytes(text[..Math.Min(40, text.Length)]))}");
        }
    }
    foreach (var a in m.GetAssemblyDefinition().GetCustomAttributes()) {
        var at = m.GetCustomAttribute(a);
        var ctor = at.Constructor.Kind == HandleKind.MemberReference ? m.GetMemberReference((MemberReferenceHandle)at.Constructor).Parent : default;
        var name = ctor.Kind == HandleKind.TypeReference ? m.GetString(m.GetTypeReference((TypeReferenceHandle)ctor).Name) : "own";
        Say($"{n} attribute {name} {Hex(m.GetBlobBytes(at.Value))}");
    }
    var pdbBytes = File.ReadAllBytes(Path.ChangeExtension(dll, ".pdb"));
    using var provider = MetadataReaderProvider.FromPortablePdbImage(ImmutableArray.Create(pdbBytes));
    var pdb = provider.GetMetadataReader();
    Say($"{n} pdb sha256 {Sha(pdbBytes)} length {pdbBytes.Length} id {Hex(pdb.DebugMetadataHeader!.Id.AsSpan())}");
    foreach (var dh in pdb.Documents) {
        var d = pdb.GetDocument(dh);
        var name = pdb.GetString(d.Name);
        Say($"{n} document {name} {Hex(pdb.GetBlobBytes(d.Hash))}");
        foreach (var ch in pdb.GetCustomDebugInformation(dh)) {
            var c = pdb.GetCustomDebugInformation(ch);
            var b = pdb.GetBlobBytes(c.Value);
            Say($"{n}   with {pdb.GetGuid(c.Kind)} {Sha(b)} length {b.Length}");
        }
    }
    foreach (var ch in pdb.GetCustomDebugInformation(EntityHandle.ModuleDefinition)) {
        var c = pdb.GetCustomDebugInformation(ch);
        var b = pdb.GetBlobBytes(c.Value);
        var kind = pdb.GetGuid(c.Kind);
        if (kind == new Guid("B5FEEC05-8CD0-4A83-96DA-466284BB4BD8")) {
            var parts = Encoding.UTF8.GetString(b).Split('\0');
            for (var i = 0; i + 1 < parts.Length; i += 2) {
                Say($"{n} option {parts[i]} {parts[i + 1]}");
            }
        } else if (kind == new Guid("7E4D4708-096E-4C5C-AEDA-CB10BA6A740D")) {
            for (var i = 0; i < b.Length;) {
                var end = Array.IndexOf(b, (byte)0, i);
                var name = Encoding.UTF8.GetString(b, i, end - i);
                var aliases = Array.IndexOf(b, (byte)0, end + 1);
                Say($"{n} against {name} {Hex(b.AsSpan(aliases + 1, 1 + 4 + 4 + 16))}");
                i = aliases + 1 + 25;
            }
        } else {
            Say($"{n} module info {kind} {Sha(b)} length {b.Length}");
        }
    }
    foreach (var f in Directory.GetFiles(dir).Where(f => f.EndsWith(".cs") || f.EndsWith(".editorconfig")).Order(StringComparer.Ordinal)) {
        var b = File.ReadAllBytes(f);
        Say($"{n} generated {Path.GetFileName(f)} {Sha(b)} length {b.Length} CR {b.Count(x => x == 13)} LF {b.Count(x => x == 10)}");
    }
}
File.WriteAllText(args[1], o.ToString(), new UTF8Encoding(false));
