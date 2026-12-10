using System.Runtime.CompilerServices;

namespace Puck.World.Browser.Engine;

/// <summary>Wires the injection seams <see cref="WorldDefinitionValidator"/> and a world's authority require installed
/// before any document parses, through the one wiring every composition root calls
/// (<see cref="WorldSchemaVocabularyHooks.Install"/>), since this engine runs a table world's authority and a hook it
/// wired differently from a hosted authority would make it a mutation door admitting what the other refuses. Machine
/// checks are deferred by passing no catalog to document validation, so a document naming a machine engine this build
/// does not ship validates with that engine named among its deferred notices.</summary>
internal static class BrowserExtensionVocabulary {
    /// <summary>Installs every Schema vocabulary hook.</summary>
    [ModuleInitializer]
    public static void Install() => WorldSchemaVocabularyHooks.Install(probeKindCheck: WorldProbeKinds.IsShipped);
}
