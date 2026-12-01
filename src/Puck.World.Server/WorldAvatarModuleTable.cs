using System.Collections.Concurrent;

namespace Puck.World.Server;

/// <summary>The avatar modules a host can resolve a claim to, by content key: every module a world it runs exports and
/// every module a seat there claimed. One table is shared by every authority a host runs
/// (<see cref="WorldInstanceHost.Admit"/>), so a body claiming an avatar in one world is admitted into another by the
/// module itself, never by a copy the traveller asserted. A module is stored under the key its own content hashes to,
/// so a resolved module is always the one the claim names.</summary>
public sealed class WorldAvatarModuleTable {
    private readonly ConcurrentDictionary<string, WorldDefinition> m_modules = new(comparer: StringComparer.Ordinal);

    /// <summary>Gets how many modules the table holds.</summary>
    public int Count => m_modules.Count;

    /// <summary>Adds every avatar a world exports (<see cref="WorldAvatarModule.Exported"/>).</summary>
    /// <param name="definition">The exporting world.</param>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public void AddExports(WorldDefinition definition) {
        foreach (var (key, module) in WorldAvatarModule.Exported(definition: definition)) {
            _ = m_modules.TryAdd(key: key, value: module);
        }
    }
    /// <summary>Adds one module under the key its content hashes to.</summary>
    /// <param name="module">The module.</param>
    /// <returns>The module's content key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="module"/> is <see langword="null"/>.</exception>
    public string Add(WorldDefinition module) {
        var key = WorldAvatarModule.Key(module: module);

        _ = m_modules.TryAdd(key: key, value: module);
        return key;
    }
    /// <summary>Resolves a claim's key to its module.</summary>
    /// <param name="key">The claimed content key.</param>
    /// <param name="module">The module, or <see langword="null"/> when the table holds none under the key.</param>
    /// <returns><see langword="true"/> when the table holds the module.</returns>
    public bool TryResolve(string key, out WorldDefinition? module) => m_modules.TryGetValue(key: key, value: out module);
}
