namespace Puck.World.Browser.Engine;

/// <summary>Holds every live entry of one kind (a compiled <see cref="BrowserSession"/>, a running
/// <see cref="BrowserTable"/>) behind an opaque integer handle: the single-threaded, process-lifetime table every
/// handle-taking export shares, since each <c>[JSExport]</c> call is otherwise stateless from the JS side.</summary>
/// <typeparam name="T">The kind of entry the handles name.</typeparam>
public static class BrowserRegistry<T> where T : class {
    private static readonly Dictionary<long, T> Entries = [];

    private static long NextHandle = 1L;

    /// <summary>Installs an entry and returns its handle.</summary>
    /// <param name="entry">The entry to install.</param>
    /// <returns>The handle.</returns>
    public static long Add(T entry) {
        ArgumentNullException.ThrowIfNull(argument: entry);

        var handle = NextHandle++;

        Entries[handle] = entry;

        return handle;
    }
    /// <summary>Releases an entry's handle, disposing the entry when it owns resources.</summary>
    /// <param name="handle">The handle.</param>
    /// <returns><see langword="true"/> when the handle named a live entry.</returns>
    public static bool Release(long handle) {
        if (!Entries.Remove(
            key: handle,
            value: out var entry
        )) {
            return false;
        }

        (entry as IDisposable)?.Dispose();

        return true;
    }
    /// <summary>Finds a live entry by handle.</summary>
    /// <param name="handle">The handle.</param>
    /// <param name="entry">The entry, or <see langword="null"/> when the handle is not (or is no longer) live.</param>
    /// <returns><see langword="true"/> when the handle names a live entry.</returns>
    public static bool TryGet(long handle, out T? entry) => Entries.TryGetValue(
        key: handle,
        value: out entry
    );
}
