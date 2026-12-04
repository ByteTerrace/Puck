using System.Runtime.CompilerServices;
using Puck.Overlays;
using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>A toast with no height in its style composes no chrome.</summary>
public sealed class OverlayToastThemeLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern OverlayGlyphSdfPack CreateGlyphs(int atlasCellWidth, int atlasCellHeight, float distanceRange, float advance, uint[] words, int glyphCount);
    private static OverlayFrameBuilder Compose(OverlayThemeValues theme) {
        var toasts = new OverlayToastStore();
        var composer = new OverlayFrameComposer(
            sources: new UnifiedOverlaySources(Console: null, BindingBar: null, Toast: toasts, FeedTick: null),
            capacity: WorldOverlayCapacity.FromSchema(),
            glyphs: CreateGlyphs(advance: 1f, atlasCellHeight: 1, atlasCellWidth: 1, distanceRange: 1, glyphCount: 1, words: [0u, 0u, 0x3F800000u]),
            frameSources: new EmptyFrames(), width: 1280, height: 900, theme: theme);

        toasts.Publish(isError: false, message: "[world.debug-view: ao]");
        _ = composer.Compose(renderTicks: 0);

        return composer.Builder;
    }

    [Fact]
    public void AToastStyleWithNoHeightDrawsNoToast() {
        var builder = Compose(theme: OverlayThemeValues.Zero);

        Assert.Equal(expected: 0, actual: builder.PanelCount);
        Assert.Equal(expected: 0, actual: builder.ElementCount);
        Assert.Equal(expected: 0, actual: builder.TextWordCount);
    }
    private sealed class EmptyFrames : IOverlayFrameSources {
        public bool TryAcquire(int key, in Puck.Shaders.RenderGraphFrameSamples samples, out Puck.Hosting.GpuImageLease lease) { lease = default; return false; }
    }
}
