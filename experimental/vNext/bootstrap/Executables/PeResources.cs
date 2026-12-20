using System.Globalization;
using System.Text;
using Puck.Formats;

namespace Puck.Executables;

/// <summary>
/// Encodes and reads the PE <c>.rsrc</c> section holding <c>RT_VERSION</c> (type 16, ID 1) and <c>RT_MANIFEST</c> (type 24, ID 1) in a three-level type/name/language tree.
/// </summary>
static class PeResources {
    const int English = 0x0409, Unicode = 0x04B0, VersionType = 16, ManifestType = 24;

    public static void Check(ExecutableImage image) {
        if (image.Identity is { } id) {
            Require.That(image.Subsystem != PeSubsystem.EfiApplication, "EXE51", "This EFI writer does not support a Windows manifest or version resource. Omit the program identity.");
            Check(id);
        }
    }

    public static void Check(ProgramIdentity id) {
        foreach (var (what, text) in new[] { ("product", id.Product), ("company", id.Company), ("description", id.Description), ("file name", id.FileName), ("version text", id.VersionText ?? id.Version) }) {
            Require.That(text.Length is > 0 and <= 128 && text.Trim() == text && !text.Any(c => char.IsControl(c) || char.IsSurrogate(c)), "EXE50",
                $"Program {what} '{text}' must be 1..=128 characters with no control characters, surrogates, or leading or trailing whitespace.");
        }
        Require.That(Numbers(id.Version) is not null, "EXE50", $"Program version '{id.Version}' must have four dot-separated integers in `0..=65535` without leading zeros (for example `1.2.3.0`).");
    }

    /// <summary>Builds the <c>.rsrc</c> section placed at <paramref name="rva"/>. Total size does not depend on <paramref name="rva"/>.</summary>
    public static byte[] Write(ProgramIdentity id, uint rva) {
        (int Type, byte[] Bytes)[] resources = [(VersionType, Version(id)), (ManifestType, Encoding.UTF8.GetBytes(Manifest(id)))];  // Ascending type IDs required for loader binary search.
        const int directory = 16, entry = 8, data = 16;
        var names = directory + entry * resources.Length;                       // Root, then one name dir and one language dir per resource type.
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
    /// Builds the Windows application manifest (<c>asInvoker</c>, Windows 10/11 compatibility, PerMonitorV2 DPI, long paths).
    /// </summary>
    /// <remarks>
    /// <c>windowsSettings</c> stays in <c>asm.v3</c> and each setting declares its own namespace; putting that namespace on
    /// <c>windowsSettings</c> causes Windows to silently ignore all settings. See https://learn.microsoft.com/en-us/windows/win32/sbscs/application-manifests.
    /// </remarks>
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

    /// <summary>Encodes <c>VS_VERSIONINFO</c> with <c>VS_FIXEDFILEINFO</c> and US-English Unicode string tables (https://learn.microsoft.com/en-us/windows/win32/menurc/vs-versioninfo).</summary>
    static byte[] Version(ProgramIdentity id) {
        var v = Numbers(id.Version)!;
        var (high, low) = ((uint)(v[0] << 16 | v[1]), (uint)(v[2] << 16 | v[3]));
        // Block layout: byte length (excluding trailing pad), value length (UTF-16 chars for text), type flag, key, value, children.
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

    /// <summary>Extracts the <see cref="ProgramIdentity"/> from <paramref name="section"/>, returning <see langword="null"/> unless re-encoding matches byte-for-byte.</summary>
    public static ProgramIdentity? Read(ReadOnlySpan<byte> section, uint rva) {
        // Locate VS_FIXEDFILEINFO signature, extract version and strings, then verify round-trip equality.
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
