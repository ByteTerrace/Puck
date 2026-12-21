using Puck.Compiler;

namespace Puck.Laws;

/// <summary>The compile-time board (spec/times.txt): its rule for slower, and the board on disk as `puckc times --keep` writes it.</summary>
public static class TimesLaws {
    public static void Keep() {
        Assert.True(Times.Slower(160, 100) && Times.Slower(16, 10), "half again and more than the floor is slower");
        Assert.True(!Times.Slower(149, 100) && !Times.Slower(9.9, 4.9) && !Times.Slower(100, 160), "within half, within the floor, or faster is not slower");
        var file = Path.Combine(Paths.Root, "spec", "times.txt");
        var lines = File.ReadAllLines(file);
        var read = Times.Lines(lines);
        var body = lines.Where(l => !l.StartsWith('#') && l.Trim().Length > 0).Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Select(p => $"{p[0]} {p[1]}").ToList();
        var written = Times.Written(lines.Where(l => l.StartsWith('#')), body.Select(n => (n, read[n].Cold, read[n].Warm)));
        Assert.True(written.SequenceEqual(lines), $"{file} written again differs, first at: {written.Zip(lines).FirstOrDefault(p => p.First != p.Second).Second}");
        string[] programs = [.. Times.Programs(Paths.Root).Select(p => p.Name), .. Times.Edits.Select(e => e.Name)];
        var wanted = programs.SelectMany(p => Times.Columns.Select(c => $"{p} {c}")).ToList();
        Assert.True(body.SequenceEqual(wanted), $"{file} has not one line for each program and stage, in order: {string.Join(", ", wanted.Except(body).Concat(body.Except(wanted)).Take(4))}");
        Console.WriteLine($"times/keep: half again and {Times.Floor} ms is slower; the {body.Count} lines of the board read back and write again as they are");
    }
}
