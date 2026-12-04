using System.Buffers.Binary;
using Puck.Overlays;
using Puck.Testing;
using Xunit;

namespace Puck.Launcher.Tests;

public sealed class OverlayGlyphCacheTests {
    private static readonly string Fonts = Path.Combine(path1: AppContext.BaseDirectory, path2: "Assets", path3: "Fonts");

    private static void CopyFont(string directory, byte[]? bytes = null) {
        var target = Path.Combine(path1: directory, path2: "source", path3: "JetBrainsMono-Regular.ttf");

        Directory.CreateDirectory(path: Path.GetDirectoryName(path: target)!);
        File.WriteAllBytes(
            bytes: (bytes ?? File.ReadAllBytes(path: Path.Combine(path1: Fonts, path2: "source", path3: "JetBrainsMono-Regular.ttf"))),
            path: target
        );
    }

    [Fact]
    public void AlternatingRepertoiresRoundTripWithoutRegeneratingAndTheFontInvalidates() {
        using var directory = new TemporaryDirectory(prefix: "puck-glyph-cache-");

        CopyFont(directory.RootPath);
        var ascii = new OverlayGlyphAtlasSet(fontsDirectory: directory.RootPath).LoadOverlayPack();
        var icons = new OverlayGlyphAtlasSet(fontsDirectory: directory.RootPath).LoadOverlayPack(extraCodePoints: [0x2190]);

        Assert.NotNull(@object: ascii);
        Assert.NotNull(@object: icons);
        Assert.Equal((OverlayGlyphSdfPack.AsciiGlyphCount + 1), icons.GlyphCount);
        var files = Directory.GetFiles(path: directory.RootPath, searchPattern: "*.pack");

        Assert.Equal(2, files.Length);
        var stamp = new DateTime(day: 1, hour: 0, kind: DateTimeKind.Utc, minute: 0, month: 1, second: 0, year: 2001);

        foreach (var file in files) { File.SetLastWriteTimeUtc(lastWriteTimeUtc: stamp, path: file); }
        Assert.Equal(ascii.Words.ToArray(), new OverlayGlyphAtlasSet(fontsDirectory: directory.RootPath).LoadOverlayPack()!.Words.ToArray());
        Assert.Equal(icons.Words.ToArray(), new OverlayGlyphAtlasSet(fontsDirectory: directory.RootPath).LoadOverlayPack(extraCodePoints: [0x2190])!.Words.ToArray());
        Assert.All(files, file => Assert.Equal(stamp, File.GetLastWriteTimeUtc(path: file)));
        // Other font bytes are another key: the same file is derived again and rewritten.
        CopyFont(directory: directory.RootPath, bytes: [.. File.ReadAllBytes(path: Path.Combine(path1: Fonts, path2: "source", path3: "JetBrainsMono-Regular.ttf")), 0]);
        Assert.NotNull(@object: new OverlayGlyphAtlasSet(fontsDirectory: directory.RootPath).LoadOverlayPack());
        Assert.NotEqual(stamp, File.GetLastWriteTimeUtc(path: Path.Combine(path1: directory.RootPath, path2: "overlay-glyphs.pack")));
    }
    [InlineData("short")]
    [InlineData("version")]
    [InlineData("dimensions")]
    [InlineData("range")]
    [Theory]
    public void MalformedCacheIsDerivedAgain(string fault) {
        using var directory = new TemporaryDirectory(prefix: "puck-glyph-corrupt-");

        CopyFont(directory.RootPath);
        var expected = new OverlayGlyphAtlasSet(fontsDirectory: directory.RootPath).LoadOverlayPack(extraCodePoints: [0x2190]);

        Assert.NotNull(@object: expected);
        var path = Assert.Single(collection: Directory.GetFiles(path: directory.RootPath, searchPattern: "*.pack"));
        var bytes = File.ReadAllBytes(path: path);
        var original = bytes.ToArray();

        switch (fault) {
            case "short": bytes = bytes[..120]; break;
            case "version": BinaryPrimitives.WriteUInt32LittleEndian(destination: bytes.AsSpan(start: 4), value: 99); break;
            case "dimensions": BinaryPrimitives.WriteInt32LittleEndian(destination: bytes.AsSpan(start: 8), value: int.MaxValue); break;
            case "range": BinaryPrimitives.WriteSingleLittleEndian(destination: bytes.AsSpan(start: 16), value: float.NaN); break;
        }
        File.WriteAllBytes(bytes: bytes, path: path);
        var actual = new OverlayGlyphAtlasSet(fontsDirectory: directory.RootPath).LoadOverlayPack(extraCodePoints: [0x2190]);

        Assert.NotNull(@object: actual);
        Assert.Equal(expected.Words.ToArray(), actual.Words.ToArray());
        // The refused cache was not served: the derivation rewrote the file as this build writes it.
        Assert.Equal(original, File.ReadAllBytes(path: path));
    }
    [Fact]
    public void MissingFontLeavesNoPack() {
        using var directory = new TemporaryDirectory(prefix: "puck-glyph-missing-");

        Assert.Null(@object: new OverlayGlyphAtlasSet(fontsDirectory: directory.RootPath).LoadOverlayPack());
    }
    [Fact]
    public void ShippedFontDerivesTheOverlayCell() {
        using var directory = new TemporaryDirectory(prefix: "puck-glyph-shipped-");

        CopyFont(directory.RootPath);
        var pack = new OverlayGlyphAtlasSet(fontsDirectory: directory.RootPath).LoadOverlayPack(extraCodePoints: [0x2190, 0x2192]);

        Assert.NotNull(@object: pack);
        Assert.Equal(47, pack.AtlasCellWidth);
        Assert.Equal(83, pack.AtlasCellHeight);
        // JetBrains Mono advances 0.6 em at 48 texels to the em, and every cell puts the pen origin 9 texels in.
        Assert.Equal(28.8f, pack.Advance, 0.001f);
        Assert.Equal(28.8f, pack.AdvanceOf(glyph: OverlayGlyphSdfPack.GlyphIndex(codePoint: 'W')), 0.001f);
        Assert.Equal(9f, pack.OriginOf(glyph: OverlayGlyphSdfPack.GlyphIndex(codePoint: '!')), 0.001f);
        Assert.NotEqual(0u, pack.Words[((OverlayGlyphSdfPack.GlyphIndex(codePoint: 'W') * 47) * 83)..][..(47 * 83)].ToArray().Max());
        Assert.NotEqual(0u, pack.Words[((OverlayGlyphSdfPack.AsciiGlyphCount * 47) * 83)..][..(47 * 83)].ToArray().Max());

        // A 12 px run's 18 px cell scales 0.6 em by 18 / 83 texels: "console" travels seven 6.246 px advances.
        var builder = new OverlayFrameBuilder(glyphs: pack, height: 600, width: 800, theme: OverlayThemeValues.Zero,
            leases: new OverlayChannelLeases(capacity: new OverlayCapacity(
                BindingBarMaxBanks: 0, BindingBarMaxModifiers: 0, BindingBarMaxSlotsPerBank: 0,
                HudElementsPerPanel: 0, HudElementsPerSeatPanel: 0, HudPanels: 0, HudSeatPanelsPerSeat: 0,
                MarkerMaxChipsPerSeat: 0, Seats: 0, WheelMaxRings: 0, WheelMaxSectorsPerRing: 0
            )));

        Assert.Equal(18, OverlayFrameBuilder.CellHeight(sizePx: 12f));
        Assert.Equal((7f * 6.2458f), builder.TextWidth(cellHeight: 18, chars: "console".Length), 0.01f);
    }
}
