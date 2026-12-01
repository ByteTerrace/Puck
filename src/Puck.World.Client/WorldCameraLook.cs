using Puck.SdfVm;

namespace Puck.World.Client;

/// <summary>
/// The look a camera program gives the view it frames, the one place a program's view settings reach a view snapshot:
/// the temporal history it keeps (<see cref="WorldCameraProgram.History"/>), the trail it leaves
/// (<see cref="WorldCameraProgram.Trail"/>) and the shade program every surface the view shows wears
/// (<see cref="WorldCameraProgram.Shade"/>). A view no program frames keeps its own. Presentation only.
/// </summary>
public static class WorldCameraLook {
    // Each program's shade, admitted once per program object, so a view keeps one SdfViewShade, and with it the bindings
    // it derived, for as long as its program stands.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldCameraProgram, Box> Shades = new();

    private sealed record Box(SdfViewShade? Shade);

    /// <summary>Returns a view dressed in a program's look: its quality without temporal reconstruction where the program
    /// keeps no history, the program's trail where it keeps one, and the program's shade.</summary>
    /// <param name="view">The view.</param>
    /// <param name="program">The program that frames the view, or <see langword="null"/> for none, which leaves the view
    /// as it is.</param>
    /// <returns>The dressed view.</returns>
    /// <exception cref="Puck.SignedDistance.SdfShadeException">The program's shade is refused.</exception>
    public static SdfViewSnapshot Dress(in SdfViewSnapshot view, WorldCameraProgram? program) {
        if (program is null) {
            return view;
        }

        var history = (program.History ?? WorldCameraHistory.Kept);

        return view with {
            Quality = ((history == WorldCameraHistory.None) ? (view.Quality with { Temporal = false }) : view.Quality),
            Trail = (((history == WorldCameraHistory.Trail) && (program.Trail is { } trail)) ? new SdfViewTrail(Strength: trail.Strength, HalfLifeSeconds: trail.HalfLife) : default),
            Shade = ShadeOf(program: program),
        };
    }
    /// <summary>Returns the shade a program lays over the views it frames, admitted once for the program, or
    /// <see langword="null"/> for a program that lays none.</summary>
    /// <param name="program">The program.</param>
    /// <returns>The shade, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="program"/> is <see langword="null"/>.</exception>
    /// <exception cref="Puck.SignedDistance.SdfShadeException">The program's shade is refused.</exception>
    public static SdfViewShade? ShadeOf(WorldCameraProgram program) {
        ArgumentNullException.ThrowIfNull(argument: program);

        return ((program.Shade is null) ? null : Shades.GetValue(key: program, derive: static program => new Box(Shade: new SdfViewShade(
            mode: (program.ShadeMode ?? Puck.SignedDistance.SdfShadeOverride.Wrap),
            program: WorldRenderSettings.CompileShade(shade: program.Shade)!))).Shade);
    }
}
