using Puck.Abstractions.Counting;
using Puck.Abstractions.Presentation;

namespace Puck.Abstractions.Tests;

/// <summary>
/// Laws for <see cref="PresentationWork"/>: a presenter's skipped presents read as <c>presentation.skipped</c> under
/// the source name it was given, only go up, and no other kind is available from it.
/// </summary>
public sealed class PresentationWorkLawTests {
    [Fact]
    public void SkipsCountUnderTheSourcesName() {
        var work = new PresentationWork(name: "presentation.vulkan");
        IWorkCounterSource source = work;

        Assert.Equal(expected: "presentation.vulkan", actual: source.Name);
        Assert.Equal(expected: ["presentation.skipped", "presentation.displayed", "presentation.repeated-refreshes", "presentation.repeated-with-frame-queued"], actual: source.WorkKinds.ToArray().Select(selector: static kind => kind.Name));
        Assert.True(condition: source.TryRead(kind: PresentationWork.Skipped, value: out var before));
        Assert.Equal(actual: before, expected: 0L);

        work.RecordSkip();
        work.RecordSkip();

        Assert.True(condition: source.TryRead(kind: PresentationWork.Skipped, value: out var after));
        Assert.Equal(actual: after, expected: 2L);
        Assert.False(condition: source.TryRead(kind: new WorkKind(name: "presentation.skipped", unit: "count", workClass: WorkClass.Deterministic), value: out var other));
        Assert.Equal(actual: other, expected: 0L);
    }
    [Fact]
    public void RepeatedRefreshesSplitByWhetherAFrameWasQueued() {
        var work = new PresentationWork(name: "presentation.directx");

        // Sixty shown presents with no repeat, then three presents over five refreshes behind a queued frame, then one
        // over two with none queued, and a record of no new present.
        work.RecordDisplayed(presents: 60L, queued: true, repeated: 0L);
        work.RecordDisplayed(presents: 3L, queued: true, repeated: 2L);
        work.RecordDisplayed(presents: 1L, queued: false, repeated: 1L);
        work.RecordDisplayed(presents: 0L, queued: false, repeated: 0L);

        Assert.True(condition: work.TryRead(kind: PresentationWork.Displayed, value: out var displayed));
        Assert.Equal(actual: displayed, expected: 64L);
        Assert.True(condition: work.TryRead(kind: PresentationWork.RepeatedRefreshes, value: out var repeated));
        Assert.Equal(actual: repeated, expected: 3L);
        Assert.True(condition: work.TryRead(kind: PresentationWork.RepeatedWithFrameQueued, value: out var queued));
        Assert.Equal(actual: queued, expected: 2L);
    }
    [Fact]
    public void AMalformedNameIsRefused() =>
        Assert.Throws<ArgumentException>(testCode: () => new PresentationWork(name: "vulkan"));
}
