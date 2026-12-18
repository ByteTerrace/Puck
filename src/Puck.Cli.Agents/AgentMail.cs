using Puck.Confinement;

namespace Puck.Cli.Agents;

// Writers hold the relay lock. The supervisor acknowledges only a message accepted by its transport, recording the text the
// session received. Unacknowledged messages are picked up under the same lock before the relay can advance.
internal sealed class AgentMail(AgentRunStore store, string id, int turn) {
    private string PathOf(int number) => store.FileOf(id: id, name: $"turn-{turn}.message-{number}.md");

    internal string Compose(AgentRunRecord run, string message) =>
        AgentMission.Read(run: run, store: store).Compose(message: message, run: run, seen: AgentMission.Seen(id: id, store: store, through: turn));
    internal void Enqueue(string text) {
        var number = 1;

        while (File.Exists(path: PathOf(number: number))) { number++; }
        using var pending = AtomicFile.StageAllText(path: PathOf(number: number), contents: text);

        pending.Commit(overwrite: false);
    }
    internal IEnumerable<(int Number, string Text)> Waiting() {
        for (var number = 1; File.Exists(path: PathOf(number: number)); number++) {
            if (!File.Exists(path: (PathOf(number: number) + ".sent"))) {
                yield return (number, File.ReadAllText(path: PathOf(number: number)));
            }
        }
    }
    internal IEnumerable<string> Sent() {
        for (var number = 1; File.Exists(path: PathOf(number: number)); number++) {
            if (File.Exists(path: (PathOf(number: number) + ".sent"))) { yield return File.ReadAllText(path: (PathOf(number: number) + ".sent")); }
        }
    }
    internal void Delivered(int number, string text) {
        using var pending = AtomicFile.StageAllText(path: (PathOf(number: number) + ".sent"), contents: text);

        pending.Commit(overwrite: false);
    }
}
