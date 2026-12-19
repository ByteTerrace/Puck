using System.Globalization;
using System.Text;
using Puck.Formats;

namespace Puck.Executables;

/// <summary>
/// The resources of a Windows program (spec/executables.md §3): its application manifest, RT_MANIFEST 1, and its version,
/// RT_VERSION 1, in the three-level tree of the PE/COFF specification's .rsrc section (type, name, language).
/// </summary>
static class PeResources {
    const int English = 0x0409, Unicode = 0x04B0, VersionType = 16, ManifestType = 24;

    public static void Check(ExecutableImage image) {
        if (image.Identity is { } id) {
            Require.That(image.Subsystem != PeSubsystem.EfiApplication, "EXE51", "an EFI application names a product, but UEFI reads neither a manifest nor a version; leave its identity out");
            Check(id);
        }
    }

    public static void Check(ProgramIdentity id) {
        foreach (var (what, text) in new[] { ("product", id.Product), ("company", id.Company), ("description", id.Description), ("file name", id.FileName), ("version text", id.VersionText ?? id.Version) }) {
            Require.That(text.Length is > 0 and <= 128 && text.Trim() == text && !text.Any(c => char.IsControl(c) || char.IsSurrogate(c)), "EXE50",
                $"the program's {what} '{text}' is not 1 to 128 characters with no control character and no space at an end; give what a player should read in the file's Properties");
        }
        Require.That(Numbers(id.Version) is not null, "EXE50", $"the program's version '{id.Version}' is not four numbers of 0 to 65535 with points between, as in 1.2.3.0; give the release's version");
    }

    /// <summary>The section's bytes for a place in memory; its length is the same for every place.</summary>
    public static byte[] Write(ProgramIdentity id, uint rva) {
        (int Type, byte[] Bytes)[] resources = [(VersionType, Version(id)), (ManifestType, Encoding.UTF8.GetBytes(Manifest(id)))];  // ascending, as the loader searches
        const int directory = 16, entry = 8, data = 16;
        var names = directory + entry * resources.Length;                       // the root, then each type's directory of one name and that name's of one language
        var entries = names + resources.Length * 2 * (directory + entry);
        var contents = entries + resources.Length * data;
        var w = new ByteWriter();
        void Directory() => w.U32(0u).U32(0u).U16(0).U16(0).U16(0);              // Characteristics, TimeDateStamp, versions, named entries
        Directory();
        w.U16(resources.Length);
        for (var i = 0; i < resources.Length; i++) {
            w.U32(resources[i].Type).U32(0x80000000u | (uint)(names + i * 2 * (directory + entry)));
        }
        for (var i = 0; i < resources.Length; i++) {
            var languages = names + (i * 2 + 1) * (directory + entry);
            Directory();
            w.U16(1).U32(1).U32(0x80000000u | (uint)languages);                  // resource 1
            Directory();
            w.U16(1).U32(English).U32(entries + i * data);
        }
        var at = contents;
        foreach (var (_, bytes) in resources) {
            w.U32(rva + (uint)at).U32(bytes.Length).U32(0u).U32(0u);              // DataRVA, Size, Codepage, Reserved
            at += bytes.Length + ByteWriter.Pad(bytes.Length, 8);
        }
        foreach (var (_, bytes) in resources) {
            w.Bytes(bytes).AlignTo(8);
        }
        return w.ToArray();
    }

    static int[]? Numbers(string version) {
        var parts = version.Split('.');
        var numbers = parts.Select(p => ushort.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n.ToString(CultureInfo.InvariantCulture) == p ? n : -1).ToArray();
        return numbers.Length == 4 && !numbers.Contains(-1) ? numbers : null;
    }

    /// <summary>
    /// https://learn.microsoft.com/en-us/windows/win32/sbscs/application-manifests: the program runs as whoever starts it, knows
    /// Windows 11 (by the id that Windows 10 had), scales itself for each monitor and takes paths past MAX_PATH. windowsSettings stays in asm.v3 and each
    /// setting names its own namespace: with that namespace on windowsSettings, Windows ignores them all and says nothing.
    /// </summary>
    static string Manifest(ProgramIdentity id) {
        static string Plain(string s) => string.Concat(s.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-'));
        return $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
              <assemblyIdentity type="win32" name="{{Plain(id.Company)}}.{{Plain(id.Product)}}.{{Plain(Path.GetFileNameWithoutExtension(id.FileName))}}" version="{{id.Version}}" processorArchitecture="amd64"/>
              <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1">
                <application>
                  <supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}"/>
                </application>
              </compatibility>
              <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3">
                <security>
                  <requestedPrivileges>
                    <requestedExecutionLevel level="asInvoker" uiAccess="false"/>
                  </requestedPrivileges>
                </security>
              </trustInfo>
              <application xmlns="urn:schemas-microsoft-com:asm.v3">
                <windowsSettings>
                  <dpiAwareness xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">PerMonitorV2</dpiAwareness>
                  <longPathAware xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">true</longPathAware>
                </windowsSettings>
              </application>
            </assembly>

            """.ReplaceLineEndings("\n");
    }

    /// <summary>
    /// https://learn.microsoft.com/en-us/windows/win32/menurc/vs-versioninfo: VS_FIXEDFILEINFO, then the strings the VERSIONINFO
    /// statement requires, in English and Unicode.
    /// </summary>
    static byte[] Version(ProgramIdentity id) {
        var v = Numbers(id.Version)!;
        var (high, low) = ((uint)(v[0] << 16 | v[1]), (uint)(v[2] << 16 | v[3]));
        // A block: its length without the padding that follows it, its value's (in characters where it is text), its kind, its key, its value, its children.
        static byte[] Block(string key, byte[] value, bool text, params byte[][] children) {
            var w = new ByteWriter().U16(0).U16(text ? value.Length / 2 : value.Length).U16(text || value.Length == 0 ? 1 : 0).Bytes(Encoding.Unicode.GetBytes(key + "\0")).AlignTo(4).Bytes(value);
            foreach (var c in children) {
                w.AlignTo(4).Bytes(c);
            }
            var bytes = w.ToArray();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes, checked((ushort)bytes.Length));
            return bytes;
        }
        static byte[] Text(string key, string value) => Block(key, Encoding.Unicode.GetBytes(value + "\0"), true);
        var fixedInfo = new ByteWriter().U32(0xFEEF04BDu).U32(0x00010000u).U32(high).U32(low).U32(high).U32(low)  // signature, structure 1.0, the file's version, the product's
            .U32(0x3Fu).U32(0u).U32(0x00040004u).U32(1u).U32(0u).U32(0u).U32(0u).ToArray();                           // every flag valid, none set; VOS_NT_WINDOWS32, VFT_APP; no subtype, no date
        return Block("VS_VERSION_INFO", fixedInfo, false,
            Block("StringFileInfo", [], true, Block($"{English:X4}{Unicode:X4}", [], true,
                Text("CompanyName", id.Company), Text("FileDescription", id.Description), Text("FileVersion", id.VersionText ?? id.Version),
                Text("InternalName", Path.GetFileNameWithoutExtension(id.FileName)), Text("OriginalFilename", id.FileName),
                Text("ProductName", id.Product), Text("ProductVersion", id.VersionText ?? id.Version))),
            Block("VarFileInfo", [], true, Block("Translation", new ByteWriter().U16(English).U16(Unicode).ToArray(), false)));
    }

    /// <summary>The identity a section was written for, or null where it is not exactly what this writer makes of one.</summary>
    public static ProgramIdentity? Read(ReadOnlySpan<byte> section, uint rva) {
        // The numbers follow the signature and the structure's version; each string its key, to its terminator. What was found counts only if it writes the same section.
        var info = section.IndexOf((ReadOnlySpan<byte>)[0xBD, 0x04, 0xEF, 0xFE, 0, 0, 1, 0]);
        if (info < 0 || info % 4 != 0 || info + 52 > section.Length) {
            return null;
        }
        int Part(ReadOnlySpan<byte> s, int at) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(s[(info + at)..]);
        var version = string.Create(CultureInfo.InvariantCulture, $"{Part(section, 10)}.{Part(section, 8)}.{Part(section, 14)}.{Part(section, 12)}");
        static string? Value(ReadOnlySpan<byte> section, string key) {
            var name = Encoding.Unicode.GetBytes(key + "\0");
            var at = section.IndexOf(name);
            if (at < 0) {
                return null;
            }
            at += name.Length;
            at += ByteWriter.Pad(at, 4);
            var end = at;
            while (end + 2 <= section.Length && (section[end] | section[end + 1]) != 0) {
                end += 2;
            }
            return end + 2 <= section.Length ? Encoding.Unicode.GetString(section[at..end]) : null;
        }
        if (Value(section, "ProductName") is not { } product || Value(section, "CompanyName") is not { } company || Value(section, "FileDescription") is not { } description
            || Value(section, "OriginalFilename") is not { } file || Value(section, "ProductVersion") is not { } text) {
            return null;
        }
        var id = new ProgramIdentity(product, company, version, description, file, text == version ? null : text);
        try {
            Check(id);
        } catch (Refusal) {
            return null;
        }
        return section.SequenceEqual(Write(id, rva)) ? id : null;
    }
}
