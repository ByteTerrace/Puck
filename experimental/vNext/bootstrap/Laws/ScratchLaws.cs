namespace Puck.Laws;

public static class ScratchLaws {
    [Law("runner/writes-in-one-place", Slow = true)]
    public static void OnePlace() {
        var temporary = Scratch.Fresh("elsewhere");
        var before = Directory.GetFiles(Scratch.Runs);
        var child = ChildRun.Of(ChildRun.Only("front/fix-json", "stub/cas"), start => {
            foreach (var name in new[] { "TMP", "TEMP", "TMPDIR" }) start.Environment[name] = temporary;
            start.Environment["DOTNET_EnableDiagnostics"] = "0";
        });
        Assert.True(child.Held(2), string.Join(" | ", child.Lines));
        Assert.True(!Directory.EnumerateFileSystemEntries(temporary).Any(), "the machine's temporary directory stayed empty");
        Assert.True(!Directory.GetFiles(Scratch.Runs).Except(before).Any(), "nothing written beside the run");
        var run = Path.Combine(Scratch.Runs, $"{(OperatingSystem.IsWindows() ? 'w' : 'l')}{child.Id:x}");
        Assert.True(!Directory.Exists(run), $"{run} went with the child");
    }
}
