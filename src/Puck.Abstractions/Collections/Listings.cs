namespace Puck.Abstractions.Collections;

/// <summary>Keeps a registry whose key names one object at a time, where the object a key named may since have been
/// replaced by another under the same key: letting go of the older one must leave the newer listed.</summary>
public static class Listings {
    /// <summary>Removes a key's entry only while it names the given object, compared by reference.</summary>
    /// <typeparam name="TKey">The key.</typeparam>
    /// <typeparam name="TValue">The listed object.</typeparam>
    /// <param name="listings">The registry.</param>
    /// <param name="key">The key the object was listed under.</param>
    /// <param name="listed">The object to let go of.</param>
    /// <returns>Whether the entry named <paramref name="listed"/> and was removed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="listings"/> is <see langword="null"/>.</exception>
    public static bool Unlist<TKey, TValue>(this Dictionary<TKey, TValue> listings, TKey key, TValue listed) where TKey : notnull where TValue : class {
        ArgumentNullException.ThrowIfNull(argument: listings);

        return (listings.TryGetValue(key: key, value: out var named) && ReferenceEquals(objA: named, objB: listed) && listings.Remove(key: key));
    }
}
