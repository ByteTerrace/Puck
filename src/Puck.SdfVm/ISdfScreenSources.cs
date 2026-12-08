using Puck.Commands;
using Puck.Hosting;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>What a screen's face is, which decides how the screen shading draws its picture. Each value IS the one the
/// screen's mapping record carries to the kernels (<c>ScreenMappingData.state.w</c>, <c>shade/sdf-environment.hlsli</c>).</summary>
public enum SdfScreenFace : byte {
    /// <summary>An opening onto another place (a window): its picture is the world beyond it, shown at that world's own
    /// luminance with no display treatment.</summary>
    Opening = 0,
    /// <summary>A display: its picture filling the face, at the display's luminance, drawn through its
    /// <see cref="SdfScreenTreatment"/>.</summary>
    Display = 1,
    /// <summary>An emitter face (<see cref="Puck.SignedDistance.SdfScreenSurface.IsEmitter"/>): no picture, only light,
    /// the mean of what its material shows over the face at the material's emissive luminance.</summary>
    Emitter = 2,
}
/// <summary>The display treatment a screen's face draws its picture through: an authored screen material's model of
/// the display's own pixel structure over the picture, which always fills the face. A view's screen fidelity scales every
/// term toward zero as a seat frames the screen. Each value IS what the screen's mapping record carries to the kernels
/// (<c>ScreenMappingData.treatment</c> and <c>.treatmentShape</c>, <c>frame/sdf-screen-mapping.hlsli</c>).</summary>
/// <param name="Scanlines">How dark the gap between source rows draws, in [0, 1].</param>
/// <param name="SubpixelStripes">How strong the red, green and blue stripes across each source column draw, in [0, 1].</param>
/// <param name="Vignette">How much the face darkens toward its corners, in [0, 1].</param>
/// <param name="Glint">How bright the rim glint at grazing view angles adds, in [0, 1].</param>
/// <param name="GlintPower">The exponent of one minus the view cosine the glint follows; positive.</param>
/// <param name="CornerRadius">The face's corner rounding, as a fraction of the face.</param>
/// <param name="EdgeSoftness">The width over which the face's edge fades to black, as a fraction of the face.</param>
public readonly record struct SdfScreenTreatment(float Scanlines, float SubpixelStripes, float Vignette, float Glint, float GlintPower,
    float CornerRadius, float EdgeSoftness) {
    /// <summary>Gets the absent treatment: the picture as its source made it.</summary>
    public static SdfScreenTreatment None => default;
    /// <summary>Gets whether this is the absent treatment, which the shading draws as a plain display.</summary>
    public bool IsNone => (this == default);
}
/// <summary>How bright a display's picture shows. Each value IS what the screen's mapping record carries to the kernels
/// (<c>ScreenMappingData.state.z</c> and <c>.display.x</c>, <c>frame/sdf-screen-mapping.hlsli</c>). An opening ignores
/// both: it shows the world beyond it at that world's own luminance.</summary>
/// <param name="Luminance">The display's peak luminance, in nits: a white picture shows at it, and the light its picture
/// casts into the room (the GPU reduction, <see cref="SdfScreenEmission"/>) scales with it.</param>
/// <param name="Adaptation">The share, in [0, 1], of the viewing eye's adaptation the picture and the light it casts
/// follow (<c>sdfEmissionAdaptationGain</c>, <see cref="SdfPhotometry.AdaptedLuminance"/>): zero shows the picture at
/// <paramref name="Luminance"/> under every exposure, so a dark scene's exposure blows it out as a camera does; one shows
/// a white picture at display white whatever the exposure, so the display reads the same by day and by night and lights
/// the room in the same proportion to its picture; between them both follow that share of the exposure's stops.</param>
/// <param name="WindowAdaptation">The share, in [0, 1], of an opening's own exposure the window carries
/// (<c>ScreenMappingData.display.y</c>); zero is physical unadapted radiance, ignored on displays.</param>
public readonly record struct SdfScreenBrightness(float Luminance, float Adaptation, float WindowAdaptation = 0f) {
    /// <summary>Gets the brightness of a display that authors none: <see cref="SdfScreenEmission.DefaultLuminance"/>, and
    /// no adaptation.</summary>
    public static SdfScreenBrightness Default => new(Adaptation: 0f, Luminance: SdfScreenEmission.DefaultLuminance, WindowAdaptation: 0f);
}
/// <summary>A captured view's mapping from each screen slot to the instance it shows.</summary>
public interface ISdfViewScreens {
    static ISdfViewScreens Empty { get; } = new NoScreens();

    string? InstanceOf(int screen);

    private sealed class NoScreens : ISdfViewScreens {
        public string? InstanceOf(int screen) => null;
    }
}

/// <summary>
/// What each diegetic screen an <see cref="SdfWorldResidency"/> renders shows: the render-graph instance whose image it
/// samples in each view, a source's or a view's, the mapping its face is drawn from, and the light it casts into the
/// room. Views of one residency render one world from different eyes, so what a screen shows is each view's own: a
/// portal seen by a seat standing in the world and the same portal seen through another portal show two images, each
/// rendered from its own eye. A screen binds the image the render graph hands the view's node for that instance when it
/// produces (<see cref="RenderGraphExternalReads"/>), under the lease the node holds until the submission that samples
/// it has finished. Every member runs on the thread that produces frames, once per screen (and view) per produced frame,
/// so an implementation answers without allocating.
/// </summary>
public interface ISdfScreenSources {
    /// <summary>Gets the program-declared screen indices the node may bind, any number of them: each frame the residency
    /// holds a slot for those that show a source or a glyph grid (<see cref="SdfWorldTables.SettleScreenSlots"/>).</summary>
    IReadOnlyList<int> Screens { get; }

    /// <summary>Returns whether this screen's acquired image can emit light. A camera viewing its own world does not
    /// emit; independent sources and views of other worlds do. The GPU reduces the acquired image itself.</summary>
    /// <param name="screen">The program-declared screen index.</param>
    /// <returns>Whether the bound image participates in the shared emission reduction.</returns>
    bool Emits(int screen);
    /// <summary>Returns how bright a screen's picture shows on a display: its peak luminance and the share of the eye's
    /// adaptation it follows. A screen drawn as an opening shows the luminance beyond it as it is, whatever this says.</summary>
    /// <param name="screen">The program-declared screen index.</param>
    /// <returns>The display's brightness; <see cref="SdfScreenBrightness.Default"/> unless the screen's row authors
    /// one.</returns>
    SdfScreenBrightness BrightnessOf(int screen) => SdfScreenBrightness.Default;
    /// <summary>Returns what a screen's face is: an opening or a display.</summary>
    /// <param name="screen">The program-declared screen index.</param>
    /// <returns>The screen's face.</returns>
    SdfScreenFace FaceOf(int screen);
    /// <summary>Returns the display treatment a screen's face draws its picture through.</summary>
    /// <param name="screen">The program-declared screen index.</param>
    /// <returns>The screen's treatment; <see cref="SdfScreenTreatment.None"/> unless its row names a screen material.</returns>
    SdfScreenTreatment TreatmentOf(int screen) => SdfScreenTreatment.None;
    /// <summary>Returns the mapping a screen publishes, which the screen shading draws its face from.</summary>
    /// <param name="screen">The program-declared screen index.</param>
    /// <returns>The screen's surface mapping, or <see langword="null"/> when it publishes none: it then shades as unbound
    /// glass.</returns>
    SourceMapping? MappingOf(int screen);
    /// <summary>Begins one residency's binding of its resident screens for a produced frame, before it asks any of them
    /// for its ripple (<see cref="TryRippleOf"/>): what every screen's answer shares that frame (the world's bodies, the
    /// presentation clock) is read once here rather than once a screen.</summary>
    void BeginBind() { }
    /// <summary>Returns the ripple a screen shows this frame, for an opening that opts in. The residency calls
    /// <see cref="BeginBind"/> first.</summary>
    /// <param name="screen">The program-declared screen index.</param>
    /// <param name="ripple">The screen's clock and contacts, or <see langword="default"/> when it does not ripple.</param>
    /// <returns><see langword="true"/> when the screen ripples; the default is a screen that never does.</returns>
    bool TryRippleOf(int screen, out SdfScreenRipple ripple) {
        ripple = default;

        return false;
    }
    /// <summary>Returns the name of the render-graph instance a screen samples in one view of the residency's frame.</summary>
    /// <param name="view">The view's index in the residency's frame (<see cref="SdfWorldView.View"/>).</param>
    /// <param name="screen">The program-declared screen index.</param>
    /// <returns>The instance's name, or <see langword="null"/> when the screen shows nothing or text in that view.</returns>
    string? ReadOf(int view, int screen);
}
