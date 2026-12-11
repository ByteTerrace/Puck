namespace Puck.Abstractions.Collections;

/// <summary>Picks a list's item by a whole number, such as the code a state cell holds: the item that value numbers,
/// counting from zero. A palette paint's ink and a slot's style case are each picked this way.</summary>
public static class NumberedItems {
    /// <summary>Returns the item <paramref name="value"/> numbers in <paramref name="items"/>.</summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="items">The items, numbered from zero.</param>
    /// <param name="value">The number, or <see langword="null"/> when the cell holds none.</param>
    /// <param name="otherwise">What a value off the list, or none, picks.</param>
    /// <returns>The numbered item, or <paramref name="otherwise"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <see langword="null"/>.</exception>
    public static T? At<T>(IReadOnlyList<T> items, long? value, T? otherwise = default) {
        ArgumentNullException.ThrowIfNull(argument: items);

        return (((value is { } index) && (index >= 0) && (index < items.Count)) ? items[(int)index] : otherwise);
    }
}
