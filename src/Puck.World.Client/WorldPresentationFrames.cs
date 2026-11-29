using Puck.Abstractions;

namespace Puck.World.Client;

/// <summary>Selects the placement subtrees this client presents. Each selection projects the delivered
/// document before it supplies mesh, light, screen and body demand. Authority and input keep their delivery.</summary>
public sealed class WorldPresentationFrames {
    private sealed class Selection(HashSet<string> disabled, int revision) {
        internal readonly HashSet<string> Disabled = disabled;
        internal readonly int Revision = revision;
        private readonly WorldDocumentDerivedTable<WorldDefinition> m_documents = new();
        private readonly CodeDerivedTable<WorldPlacementsSection, Branches> m_branches = new();

        private sealed class Branches {
            internal readonly HashSet<string> Hidden;
            internal readonly WorldPlacementsSection Section;
            internal Branches(WorldPlacementsSection section, HashSet<string> roots) {
                Hidden = new(roots, StringComparer.Ordinal);
                var rows = section.Rows ?? [];
                // A parent may be declared after its children. Visit each outgoing dependency once.
                var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (var row in rows) {
                    Add(row.Parent, row.Id);
                    Add(row.PresentationFrame, row.Id);
                    Add(row.Attach?.Placement, row.Id);
                }
                var pending = new Queue<string>(roots);
                while (pending.TryDequeue(out var parent)) {
                    if (!children.TryGetValue(parent, out var dependents)) { continue; }
                    foreach (var child in dependents) { if (Hidden.Add(child)) { pending.Enqueue(child); } }
                }
                Section = section with { Rows = rows.Where(row => !Hidden.Contains(row.Id)).ToArray() };
                void Add(string? parent, string child) {
                    if (parent is null) { return; }
                    if (!children.TryGetValue(parent, out var list)) { children.Add(parent, list = []); }
                    list.Add(child);
                }
            }
        }

        internal WorldDefinition Project(WorldDefinition document) {
            if (document.PlacementsRaw is not { } section) { return document; }
            var branches = m_branches.GetValue(section, Build);
            bool Presented(string? frame) => frame is null || !branches.Hidden.Contains(frame);
            bool LightShown(WorldRenderLight light) {
                var anchor = light is WorldRenderLight.Occluder occluder ? occluder.Anchor : WorldEnvironmentResolve.RangedAnchor(light);
                return Presented(light.PresentationFrame) && (anchor is not WorldAnchor.Placement placement || Presented(placement.PlacementId));
            }
            return document with {
                PlacementsRaw = branches.Section,
                ScreensRaw = document.ScreensRaw?.Where(screen => Presented(screen.PresentationFrame) && Presented(screen.Parent)).ToArray(),
                RenderRaw = document.RenderRaw is { Lighting: { Lights: { } lights } lighting } render
                    ? render with { Lighting = lighting with { Lights = lights.Where(LightShown).ToArray() } } : document.RenderRaw
            };
        }
        private Func<WorldDefinition, WorldDefinition>? m_build;
        internal WorldDefinition Read(WorldDefinition document) => m_documents.GetValue(document, m_build ??= Project);
        private Branches Build(WorldPlacementsSection section) => new(section, Disabled);
    }
    private Selection m_selection = new(new(StringComparer.Ordinal), 0);
    /// <summary>Gets the revision every scene consumer watches for an operator change.</summary>
    public int Revision => Volatile.Read(ref m_selection).Revision;
    /// <summary>Returns the current presentation of one delivery, preserving its rows and the simulation's original indices.</summary>
    public WorldDefinition Of(WorldDefinition document) {
        var selection = Volatile.Read(ref m_selection);
        return selection.Disabled.Count == 0 ? document : selection.Read(document);
    }
    /// <summary>Sets a local subtree override. Restoring one frame keeps independent overrides on its descendants.</summary>
    public void Set(string id, bool enabled) {
        Selection prior;
        Selection next;
        do {
            prior = Volatile.Read(ref m_selection);
            if (prior.Disabled.Contains(id) != enabled) { return; }
            var disabled = new HashSet<string>(prior.Disabled, StringComparer.Ordinal);
            if (enabled) { disabled.Remove(id); } else { disabled.Add(id); }
            next = new(disabled, prior.Revision + 1);
        } while (Interlocked.CompareExchange(ref m_selection, next, prior) != prior);
    }
}
