namespace Puck.Laws;

/// <summary>
/// What several laws share: made when one first asks, and kept. Its memory is charged to it, against bounds of its own, and never to the
/// law that happened to ask first; so a law takes the same alone, in any group and in the full run.
/// </summary>
/// <param name="name">What it is, for the runner to name it by.</param>
/// <param name="most">What making it may take, in MiB.</param>
/// <param name="keeps">What it may keep, in MiB, beside the fixtures it is made of.</param>
public sealed class Shared<T>(string name, Func<T> make, int most = Runner.Most, int keeps = Runner.Keeps) {
    T? made;
    volatile bool ready;
    internal Meter Meter { get; init; } = Meter.Own;

    public T Value {
        get {
            if (!ready) {
                // The meter makes one at a time and takes its own lock first, so two that need each other's parts cannot wait on each other.
                Meter.Once(() => {
                    if (!ready) {
                        made = Meter.Make(name, make, most, keeps);
                        ready = true;
                    }
                });
            }
            return made!;
        }
    }
}
