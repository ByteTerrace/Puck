namespace Puck.World.Browser.Engine;

/// <summary>The engine identity every export answers with — pure C#, unaware of the JS interop shims in
/// <c>Puck.World.Browser.Exports</c> so it can be linked directly into
/// <c>tests/Puck.World.Browser.Tests</c> as source.</summary>
public static class BrowserEngineInfo {
    /// <summary>Builds the version payload every <c>Version</c> export returns.</summary>
    public static BrowserVersion Describe() => new(
        SchemaVersion: WorldDefinition.SchemaVersion,
        SchemaIdentity: WorldSchema.BuiltIdentity,
        Engine: "Puck.World.Browser",
        Commit: WorldSchema.SourceRevision
    );
}
/// <summary>The engine identity payload — the JSON-string wire shape every <c>Version</c> export marshals.</summary>
/// <param name="SchemaVersion">The world document schema tag this build parses and validates against.</param>
/// <param name="SchemaIdentity">The content identity of the world schema this build was built with
/// (<see cref="WorldSchema.BuiltIdentity"/>), which a schema bundle must carry as its <c>x-puck.identity</c> for the
/// studio to boot this engine against it; <see langword="null"/> for a build that carries none.</param>
/// <param name="Engine">The engine's own name, so a caller juggling more than one embedded engine can tell them apart.</param>
/// <param name="Commit">The commit the build was made at (<see cref="WorldSchema.SourceRevision"/>), shown as provenance and
/// never compared, or <see langword="null"/> for a build outside a git tree.</param>
public readonly record struct BrowserVersion(string SchemaVersion, string? SchemaIdentity, string Engine, string? Commit);
