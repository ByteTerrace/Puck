using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>What a participant's control-application set engages: the one derivation of the engagement context family
/// (<see cref="WorldContextFamilies.Engagement"/>), read by a local seat's binding sync over its own grant table and by
/// an authority publishing a remote seat's input (<see cref="WorldInputRuntime.Publish"/>), so a seat playing from
/// another machine switches to a tabletop's or a craft's controls exactly as a local seat does.</summary>
/// <param name="State">The engagement family's state: one of the <see cref="WorldContextFamilies"/> engagement
/// states.</param>
/// <param name="Possessed">The body the set drives in place of the participant's own, or -1.</param>
/// <param name="Screen">The screen the participant is captured on, or -1 while it is not captured on one.</param>
/// <param name="Tabletop">The placement id of the tabletop the participant sits at, or <see langword="null"/>.</param>
public readonly record struct WorldEngagementContext(string State, int Possessed, int Screen, string? Tabletop) {
    /// <summary>Derives the engagement context of one participant's control-application set.</summary>
    /// <param name="applications">The participant's control applications.</param>
    /// <param name="ownBody">The 0-based index of the participant's own body.</param>
    /// <param name="screens">The screens the document declares, which say whether a captured screen shows a window or
    /// monitor capture.</param>
    /// <returns>The context; a set holding the participant's own body captures nothing and possesses nothing.</returns>
    public static WorldEngagementContext Of(IReadOnlyList<ControlApplication> applications, int ownBody, IReadOnlyList<WorldScreen> screens) {
        var own = GrantSubject.Body(index: ownBody);
        var holdsOwn = false;
        var composed = false;
        var possessed = -1;
        var screen = -1;
        string? tabletop = null;

        for (var index = 0; (index < applications.Count); index++) {
            var target = applications[index].Target;

            if (target == own) {
                holdsOwn = true;
                continue;
            }
            composed = true;
            if ((target.Kind == GrantSubjectKind.Body) && (possessed < 0)) {
                possessed = target.Value;
            } else if ((target.Kind == GrantSubjectKind.Screen) && (screen < 0)) {
                screen = target.Value;
            } else if ((target.Kind == GrantSubjectKind.Placement) && (tabletop is null)) {
                tabletop = target.Id;
            }
        }
        // A mirrored set (one that keeps the participant's own body) still walks its avatar: it sits nowhere, is captured
        // on no screen and possesses nothing.
        if (holdsOwn) {
            return new(State: (composed ? WorldContextFamilies.EngagementEngaged : WorldContextFamilies.EngagementNone), Possessed: -1, Screen: -1, Tabletop: null);
        }

        var state = ((tabletop is not null)
            ? WorldContextFamilies.EngagementTabletop
            : (WorldImageProducerSettings.IsPassthroughCapture(source: FindScreen(screen: screen, screens: screens)?.Source)
            ? WorldContextFamilies.EngagementPassthrough
            : ((possessed >= 0)
            ? WorldContextFamilies.EngagementBody
            : (composed
            ? WorldContextFamilies.EngagementEngaged
            : WorldContextFamilies.EngagementNone))));

        return new(State: state, Possessed: possessed, Screen: screen, Tabletop: tabletop);
    }
    /// <summary>Returns the declared screen of an index.</summary>
    /// <param name="screen">The screen's index, or a negative value for none.</param>
    /// <param name="screens">The declared screens.</param>
    /// <returns>The screen, or <see langword="null"/> when none is declared at that index.</returns>
    public static WorldScreen? FindScreen(int screen, IReadOnlyList<WorldScreen> screens) {
        if (screen < 0) { return null; }
        for (var index = 0; (index < screens.Count); index++) {
            if (screens[index].Index == screen) { return screens[index]; }
        }
        return null;
    }
}
