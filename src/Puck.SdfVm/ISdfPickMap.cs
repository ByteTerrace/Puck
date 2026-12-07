namespace Puck.SdfVm;

/// <summary>An immutable host identity snapshot matching one frame's instance and mesh draw ordinals. It remains valid
/// after the host rebuilds its scene, so an asynchronous pick cannot reinterpret a reused ordinal.</summary>
public interface ISdfPickMap {
    /// <summary>Resolves a visibility identity to host presentation data.</summary>
    /// <param name="identity">The packed visibility kind and source.</param>
    /// <returns>The host identity, or null for background or geometry the host does not name.</returns>
    object? Resolve(uint identity);
    /// <summary>Writes the host's captured name of a rendered material into a caller's buffer, so a reader that names
    /// a pick every frame allocates nothing.</summary>
    /// <param name="identity">The captured winning instance identity.</param>
    /// <param name="material">The program-relative material index.</param>
    /// <param name="destination">The buffer the name is written to.</param>
    /// <param name="written">The characters written, zero when this returns <see langword="false"/>.</param>
    /// <returns><see langword="false"/> when the host has no name for the material or the name does not fit.</returns>
    bool TryWriteMaterialName(uint identity, int material, Span<char> destination, out int written) {
        written = 0;

        return false;
    }
    /// <summary>Returns the host's name for what an identity shows, as authored (a placement and its creation, a body and
    /// the creation it wears), written as space-separated <c>key=value</c> pairs a log line carries as they stand; or
    /// <see langword="null"/> when the host names nothing there.</summary>
    /// <param name="identity">The packed visibility kind and source.</param>
    /// <returns>The name, or <see langword="null"/>.</returns>
    string? Name(uint identity) => null;
    /// <summary>Returns the host's name, as <see cref="Name(uint)"/> writes it, for a host identity a resolve answers (as
    /// <see cref="Resolve"/> returns it); or <see langword="null"/> when the host names nothing there.</summary>
    /// <param name="target">The host identity.</param>
    /// <returns>The name, or <see langword="null"/>.</returns>
    string? NameOf(object target) => null;
}
