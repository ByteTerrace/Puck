namespace Puck.Laws;

/// <summary>
/// What several laws share: made when one first asks, and kept. Its memory is charged to it, against bounds of its own, and never to the
/// law that happened to ask first; so a law takes the same alone, in any group and in the full run.
/// </summary>
/// <param name="most">What making it may take, in MiB.</param>
/// <param name="keeps">What it may keep, in MiB.</param>
public sealed class Shared<T>(string name, Func<T> make, int most = Runner.Most, int keeps = Runner.Keeps) {
    readonly Lazy<T> made = new(make);
    internal Meter Meter { get; init; } = Meter.Own;
    public string Name => name;
    public (int Most, int Keeps) Bounds => (most, keeps);
    public T Value => made.Value;
}
