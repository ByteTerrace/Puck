using Puck.Compiler;

namespace Puck.Laws;

/// <summary>Checks the compile-time baseline (`spec/times.txt`): regression threshold and round-trip serialization.</summary>
public static class TimesLaws {
    public static void Keep() {
        Assert.True(Times.Slower(160, 100) && Times.Slower(16, 10), "1.5x or more and above the floor must count as slower");
        Assert.True(!Times.Slower(149, 100) && !Times.Slower(9.9, 4.9) && !Times.Slower(100, 160), "below 1.5x, below the floor, or faster must not count as slower");
        var file = Path.Combine(Paths.Root, "spec", "times.txt");
        var lines = File.ReadAllLines(file);
        var read = Times.Lines(lines);
        var body = lines.Where(l => !l.StartsWith('#') && l.Trim().Length > 0).Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Select(p => $"{p[0]} {p[1]}").ToList();
        var written = Times.Written(lines.Where(l => l.StartsWith('#')), body.Select(n => (n, read[n].Cold, read[n].Warm)));
        Assert.True(written.SequenceEqual(lines), $"{file} differs after round-trip, first at: {written.Zip(lines).FirstOrDefault(p => p.First != p.Second).Second}");
        string[] programs = [.. Times.Programs(Paths.Root).Select(p => p.Name), .. Times.Edits.Select(e => e.Name)];
        var wanted = programs.SelectMany(p => Times.Columns.Select(c => $"{p} {c}")).ToList();
        Assert.True(body.SequenceEqual(wanted), $"{file} must list each program and stage once in order: {string.Join(", ", wanted.Except(body).Concat(body.Except(wanted)).Take(4))}");
        Console.WriteLine($"times/keep: 1.5x and {Times.Floor} ms threshold verified; {body.Count} baseline lines round-trip");
    }
}
