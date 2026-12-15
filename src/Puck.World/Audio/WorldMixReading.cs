using System.Text.Json.Nodes;

namespace Puck.World.Audio;

/// <summary>Counts at the output of this host's mixer. Each frame belongs to a single
/// quantum with sound, a fully silent mix, or a callback with no mix available.</summary>
internal readonly record struct WorldMixReading(string State, long Active, long Silent, long Unavailable, long Faults, int Retries) {
    internal JsonObject Since(WorldMixReading start) {
        var active = Active - start.Active;
        var silent = Silent - start.Silent;
        var missing = Unavailable - start.Unavailable;
        var faults = Faults - start.Faults;
        var retries = Retries - start.Retries;
        return new JsonObject {
            ["start"] = start.State,
            ["end"] = State,
            ["sampleRate"] = Puck.Audio.Mixing.AudioMixer.SampleRate,
            ["activeFrames"] = active,
            ["silentFrames"] = silent,
            ["unavailableFrames"] = missing,
            ["fillFaults"] = faults,
            ["rebindAttempts"] = retries,
            ["status"] = faults > 0 || retries > 0 || missing > 0 ? "interrupted" :
                start.State != "playing" || State != "playing" || active + silent <= 0 ? "unmeasured" :
                active == 0 ? "silent" : "delivered"
        };
    }
}
