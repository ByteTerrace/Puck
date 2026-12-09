using Puck.Hosting;
using Puck.SdfVm;
using Puck.World.Client;

namespace Puck.World;

public sealed partial class WorldScreenBinder {
    // A built view with its live resolution and the demand and display heights it is measured at, in one copy: for a
    // view another component builds. A view the binder builds itself takes ResolutionOf's values as it is built.
    private SdfViewSnapshot ResolveResolution(SdfViewSnapshot view, string name, uint width, uint height) {
        var resolution = ResolutionOf(name: name, width: width, height: height);

        return view with {
            RenderScale = resolution.RenderScaleOr(own: view.RenderScale),
            ResolvedRenderScale = resolution.ResolvedRenderScaleOr(own: view.ResolvedRenderScale),
            UpscaleSharpness = resolution.UpscaleSharpnessOr(own: view.UpscaleSharpness),
            Quality = resolution.Dress(quality: view.Quality),
            BloomQuality = resolution.BloomQualityOr(own: view.BloomQuality),
            DemandHeight = height,
            DisplayHeight = resolution.DisplayHeight,
        };
    }
    // A named view's live resolution at its allocated size and the display height it is shown at, advanced once a frame
    // (WorldFramePresenter.ResolveResolution): what every view the binder films is built with, so its snapshot is made
    // once. Without a presenter a view keeps its own resolution and is shown at no display height.
    private ViewResolution ResolutionOf(string name, uint width, uint height) => ((Presenter is { } presenter)
        ? new ViewResolution(Live: presenter.ResolveResolution(name: name, width: width, height: height), DisplayHeight: presenter.FilmedDisplayHeight(name))
        : default);

    private readonly record struct ViewResolution(WorldViewResolution? Live, float? DisplayHeight) {
        public float RenderScaleOr(float own) => (Live?.RenderScale ?? own);
        public float ResolvedRenderScaleOr(float own) => (Live?.ResolvedRenderScale ?? own);
        public float UpscaleSharpnessOr(float own) => (Live?.UpscaleSharpness ?? own);
        public BloomQuality BloomQualityOr(BloomQuality own) => (Live?.BloomQuality ?? own);
        public SdfViewQuality Dress(SdfViewQuality quality) => ((Live is { } live) ? live.Dress(quality: quality) : quality);
    }
}
