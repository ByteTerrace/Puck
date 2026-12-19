using Puck.Formats;

namespace Puck.Laws;

public static unsafe partial class GpuCallLaws {
    /// <summary>A session driven one operation at a time so a law can stop between an acquire and a submit or between a handover and its reply.</summary>
    sealed class Window : IDisposable {
        public readonly GpuStandIn Driver;
        readonly nint block, program, schema, region;
        readonly int length;
        public readonly Places Gpu;
        public nint Device => Gpu.At("device");
        public nint Drawing => Gpu.At("drawing");

        public Window(GpuStandIn.Machine? machine = null, bool fragment = true, bool resources = false) {
            Driver = new(machine ?? new());
            var layout = new Layouts(GpuStandIn.Compiled, "Gpu", "Block");
            block = Driver.Room(layout.Size);
            Gpu = new(block, layout);
            Assert.Equal(0L, Driver.Call("Gpu", "open", Driver.Table, block, Driver.Room(4096)), "open");
            var (slice, other, shaders) = Programs();
            Driver.Serve(shaders[0]);
            if (fragment) {
                Driver.Serve(shaders[1]);
            }
            var bytes = resources ? other : slice;
            program = Driver.Room(bytes);
            length = bytes.Length;
            schema = Driver.Room(Plans.Slice.PresentSchema.Bytes);
            region = Region(Driver);
            Publish(region, 7);
        }

        public long Prepare() => Driver.Call("Drawing", "prepare", Driver.Table, Device, Drawing, 0, program, length, 16, schema);
        public bool Target() => (Driver.Call("Drawing", "offscreen", Device, Drawing, 256, 128) & 1) != 0;
        public bool Begin() => (Driver.Call("Gpu", "begin_frame", Driver.Table, block) & 1) != 0;
        public void Draw(string view, long tick) => Assert.Equal(0L, Driver.Call("Drawing", "execute", Driver.Table, Device, Drawing, Gpu.At(view), 0, region, tick << 16), "draw");
        public bool Present() => (Driver.Call("Gpu", "present", Driver.Table, block) & 1) != 0;
        public void RefuseSubmit() {
            Assert.True(Begin(), "begin");
            Draw("view", 7);
            Driver.Fail = "vkQueueSubmit2";
            Assert.True(!Present(), "submit refused");
        }
        public void Resize() {
            Driver.Window = (960, 540);
            Driver.Call("Swapchains", "resized", Gpu.At("swapchains"));
        }
        public void Work() => Driver.Apart(() => Driver.Call("Swapchains", "work", Driver.Table, Device, Gpu.At("swapchains"), Gpu.At("pacer"), (long)Gpu["timeline"]));
        public void Frame() {
            Assert.True(Begin(), "the frame begins");
            Draw("view", 7);
            Assert.True(Present(), "present");
        }
        public void Dispose() {
            try {
                Driver.Call("Gpu", "close", block);
            } finally {
                Driver.Dispose();
            }
        }
    }

    [Law("gpu/zero-extent")]
    public static void ZeroExtent() {
        using var w = new Window();
        Assert.Equal(0L, w.Prepare(), "prepare");
        w.Driver.Rung = w.Work;
        w.Resize();
        w.Driver.Window = (0, 0);
        w.Frame();
        Assert.Equal(1UL, w.Gpu["swapchains.builds"], "minimized, keep the last chain");
        w.Resize();
        w.Frame();
        w.Frame();
        Assert.Equal(2UL, w.Gpu["swapchains.builds"], "one replacement on restore");
    }

    [Law("gpu/view-still-busy")]
    public static void ViewStillBusy() {
        using var w = new Window();
        Assert.Equal(0L, w.Prepare(), "prepare");
        Assert.True(w.Target(), "target");
        w.Driver.Call("Drawing", "begin_view", w.Device, w.Drawing);
        w.Draw("drawing.offscreen.view", 7);
        w.Driver.Fail = "vkWaitForFences";
        Assert.Equal(0L, w.Driver.Call("Drawing", "end_view", w.Device, w.Drawing), "no pixels while busy");
        Assert.Equal(0UL, w.Gpu["drawing.offscreen.view.commands"], "recording ended even on timeout");
        w.Driver.Call("Drawing", "begin_view", w.Device, w.Drawing);
        w.Draw("drawing.offscreen.view", 7);
        Assert.True(w.Driver.Call("Drawing", "end_view", w.Device, w.Drawing) != 0, "drain before recording again");
    }

    [Law("gpu/failed-frames-never-release")]
    public static void FailedFramesNeverRelease() {
        using var s = new GpuStandIn(new());
        var (slice, _, shaders) = Programs();
        foreach (var shader in shaders) {
            s.Serve(shader);
        }
        var (program, schema, region, area) = (s.Serve(slice), s.Room(Plans.Slice.PresentSchema.Bytes), Region(s), s.Room((int)s.Call("Frames", "room")));
        Publish(region, 1);
        Assert.Equal(1L, s.Call("Frames", "open", s.Table, area, 0) & 1, "open");
        long Frame() => s.Call("Frames", "frame", s.Table, area, 1, region, schema, program, 16, 60, 0);
        Frame();
        s.Apart(() => s.Call("Frames", "swapchain", s.Table, area));
        for (var attempt = 0; attempt < 3; attempt++) {
            s.Fail = "vkQueueSubmit2";
            Assert.Equal(0L, Frame(), "only submitted work can advance the scene");
        }
        Assert.Equal(0L, Frame(), "one submission");
        Assert.Equal(0L, Frame(), "two submissions");
        Assert.Equal(1L, Frame(), "three submissions");
        s.Call("Frames", "finish", s.Table, area, 0, 0);
    }

    [Law("gpu/lost-during-build")]
    public static void LostDuringBuild() {
        using var w = new Window();
        Assert.Equal(0L, w.Prepare(), "prepare");
        w.Driver.Rung = w.Work;
        w.Resize();
        w.Driver.Fail = "vkGetPhysicalDeviceSurfaceCapabilitiesKHR";
        w.Driver.Error = -1000000000;
        w.Frame();
        Assert.True(!w.Begin(), "the old surface was lost during the check");
        w.Frame();
        Assert.Equal(2, w.Driver.Surfaces, "a new surface for the same window");
        Assert.Equal(1UL, w.Gpu["swapchains.current"], "drawing on its chain");
    }

    [Law("gpu/lost-before-first-image")]
    public static void LostBeforeFirstImage() {
        var losses = Enumerable.Range(1, 5).ToDictionary(i => i, _ => -1000000000);
        using var w = new Window(new GpuStandIn.Machine { Acquires = losses });
        Assert.Equal(0L, w.Prepare(), "prepare");
        w.Driver.Rung = w.Work;
        for (var i = 0; i < losses.Count; i++) {
            Assert.True(!w.Begin(), "a fresh surface is needed");
            w.Work();
        }
        Assert.Equal(6UL, w.Gpu["swapchains.builds"], "a chain with no presents does not need a later present to retire");
        w.Frame();
    }

    [Law("gpu/lost-with-full-ring")]
    public static void LostWithFullRing() {
        using var w = new Window(new GpuStandIn.Machine { Acquires = new Dictionary<int, int> { [4] = -1000000000 } });
        Assert.Equal(0L, w.Prepare(), "prepare");
        w.Driver.Rung = w.Work;
        w.Driver.HoldFences = true;
        for (uint i = 0; i < 3; i++) {
            w.Resize();
            w.Driver.Window = (960 + i, 540);
            w.Frame();
        }
        Assert.Equal(4UL, w.Gpu["swapchains.builds"], "one chain in each place");
        Assert.True(!w.Begin(), "lost surface and no room for a new chain");
        w.Driver.HoldFences = false;
        w.Driver.Clock += 100_000_000;
        for (var i = 0; i < 3; i++) {
            if (w.Begin()) {
                w.Draw("view", 7);
                Assert.True(w.Present(), "the new surface presents");
                Assert.Equal(5UL, w.Gpu["swapchains.builds"], "the freed place holds the replacement");
                return;
            }
            w.Work();
        }
        Assert.True(false, "the released chain's fence must still be polled during replacement");
    }

    [Law("gpu/recheck-surface")]
    public static void RecheckSurface() {
        foreach (var query in new[] { "vkGetPhysicalDeviceSurfaceSupportKHR", "vkGetPhysicalDeviceSurfaceFormatsKHR", "vkGetPhysicalDeviceSurfaceCapabilities2KHR" }) {
            using var w = new Window(new GpuStandIn.Machine { Acquires = new Dictionary<int, int> { [1] = -1000000000 } });
            Assert.Equal(0L, w.Prepare(), "prepare");
            w.Driver.Rung = w.Work;
            w.Driver.Fail = query;
            Assert.True(!w.Begin(), "surface lost at acquire");
            Assert.Equal(1UL, w.Gpu["swapchains.builds"], $"reject a fresh surface that fails {query}");
            Assert.True(!w.Begin(), "request another surface");
            w.Frame();
            Assert.Equal(3, w.Driver.Surfaces, "the third surface supports the session");
        }
    }

    [Law("gpu/retry-before-resize")]
    public static void RetryBeforeResize() => RetryAcrossChange(false);

    [Law("gpu/retry-before-surface-loss")]
    public static void RetryBeforeLoss() => RetryAcrossChange(true);

    static void RetryAcrossChange(bool lost) {
        using var w = new Window(new GpuStandIn.Machine { Presents = lost ? new Dictionary<int, int> { [2] = -1000000000 } : new Dictionary<int, int>() });
        Assert.Equal(0L, w.Prepare(), "prepare");
        w.Driver.Rung = w.Work;
        w.Frame();
        w.RefuseSubmit();
        w.Resize();
        w.Work();
        Assert.Equal(1UL, w.Gpu["swapchains.builds"], "a size event alone never starts the worker");
        Assert.True(w.Begin(), "the retry begins on the original chain");
        w.Draw("view", 7);
        Assert.Equal(!lost, w.Present(), "the original image is submitted before the handover");
        Assert.Equal(2, w.Driver.Acquires, "the semaphore is consumed once");
        for (var i = 0; i < 5; i++) {
            w.Frame();
            w.Work();
        }
        Assert.Equal(1UL, w.Gpu["swapchains.current"], "frames use the replacement");
        Assert.Equal(1UL, w.Gpu["swapchains.retired"], "the old chain retires");
        Assert.Equal(lost ? 2 : 1, w.Driver.Surfaces, "only surface loss needs a new surface");
    }

    [Law("gpu/close-after-submit-failure")]
    public static void CloseAfterFailure() {
        using var w = new Window();
        Assert.Equal(0L, w.Prepare(), "prepare");
        w.RefuseSubmit();
        w.Resize();
        w.Work();
        Assert.Equal(1, w.Driver.Acquires, "close with an acquired image and a signalled semaphore");
    }

    [Law("gpu/submit-again")]
    public static void SubmitAgain() {
        using var w = new Window();
        Assert.Equal(0L, w.Prepare(), "prepare");
        w.Driver.HoldFences = true; // a reset refusal is for the slot, not a collected present
        w.Frame();
        foreach (var failure in new[] { "vkQueueSubmit2", "vkEndCommandBuffer", "vkBeginCommandBuffer", "vkResetCommandBuffer", "vkResetFences" }) {
            w.Driver.Fail = failure;
            var before = w.Driver.Acquires;
            if (w.Begin()) {
                w.Draw("view", 7);
                Assert.True(!w.Present(), failure);
            }
            w.Frame();
            Assert.Equal(before + 1, w.Driver.Acquires, $"reuse the acquired image after {failure}");
        }
        w.Driver.Fail = "vkWaitForFences";
        Assert.True(!w.Begin(), "a slot still in flight cannot be reused");
        w.Frame();
    }

    [Law("gpu/all-present-fences")]
    public static void AllPresentFences() {
        using var w = new Window();
        Assert.Equal(0L, w.Prepare(), "prepare");
        w.Driver.HoldFences = true;
        for (var i = 0; i < 32; i++) {
            w.Frame();
        }
        Assert.Equal(32UL, w.Gpu["swapchains.chains[0].outstanding"], "the last fence counts");
        var began = w.Begin();
        if (began) {
            w.Present();
        }
        Assert.Equal(32, w.Driver.Presents, "no present without a fence");
        Assert.Equal(32, w.Driver.Acquires, "no image taken without a fence");
        w.Driver.HoldFences = false;
        w.Frame();
        Assert.Equal(33, w.Driver.Presents, "resumes when one is free");
    }

    [Law("gpu/missing-fragment")]
    public static void MissingFragment() {
        using var w = new Window(fragment: false);
        Assert.Equal(7L, w.Prepare(), "no pipeline when the fragment is absent");
        // The stand-in checks that nothing survives the device, including the vertex module.
    }

    [Law("gpu/which-return")]
    public static void WhichReturn() {
        using var w = new Window();
        Assert.Equal(0L, w.Prepare(), "prepare");
        w.Frame();
        w.Frame();
        Assert.Equal(1UL, GpuLinuxLaws.BlockedReturn(w.Gpu)?.Id ?? 0, "frame two waited for present one");
        w.Driver.Clock += 100_000_000;
        w.Frame();
        Assert.True(GpuLinuxLaws.BlockedReturn(w.Gpu) is null, "an immediate return says nothing");
        w.Driver.Fail = "vkWaitForPresent2KHR";
        w.Frame();
        Assert.True(GpuLinuxLaws.BlockedReturn(w.Gpu) is null, "a timeout cannot make the previous immediate return a clock");
    }

    [Law("gpu/late-worker")]
    public static void LateWorker() {
        using var w = new Window();
        Assert.Equal(0L, w.Prepare(), "prepare");
        w.Resize();
        w.Frame();      // no worker answers any of the ten waits
        Assert.True(!w.Begin(), "the worker still owns oldSwapchain after timeout");
        w.Work();
        w.Frame();
        Assert.Equal(1UL, w.Gpu["swapchains.current"], "takes the late answer once");
    }

    [Law("gpu/replacement-failed")]
    public static void ReplacementFailed() {
        foreach (var call in new[] { "vkCreateSwapchainKHR", "vkGetSwapchainImagesKHR", "vkCreateImageView", "vkCreateSemaphore" }) {
            using var w = new Window();
            Assert.Equal(0L, w.Prepare(), "prepare");
            w.Driver.Rung = w.Work;
            w.Resize();
            w.Driver.Fail = call;
            w.Frame();
            Assert.Equal(1UL, w.Gpu["swapchains.builds"], $"{call} cannot publish a partial swapchain");
            if (!w.Begin()) {
                Assert.True(w.Begin(), "retry the replacement");
            }
            w.Draw("view", 7);
            Assert.True(w.Present(), "the replacement works");
            Assert.Equal(2UL, w.Gpu["swapchains.builds"], "a fresh swapchain, with no retired predecessor given to Vulkan");
        }
    }

    [Law("gpu/last-fixed32")]
    public static void LastFixed32() {
        using var w = new Window();
        var s = w.Driver;
        const int bytes = 1024;
        var frame = FrameProgram.Decode(Programs().Slice);
        var pass = frame.Passes[0] with { Push = new PushSource[] { new(PushSource.PresentFixed32, 0, 2, bytes - 8, 1) } };
        var program = frame with { Passes = new[] { pass } };
        program.Validate(bytes);
        var encoded = program.Encode();
        var region = s.Room(64 + (3 * (64 + (2 * bytes))));
        var slot = region + 64;
        var schema = Digest.Of("two trailing fixed32"u8).Bytes;
        schema.CopyTo(new Span<byte>((void*)(slot + 16), 32));
        (*(ulong*)slot, *(ulong*)(slot + 8), *(uint*)(slot + 52)) = (2, 2, 1);
        var end = slot + 64 + (2 * bytes);
        (*(int*)(end - 8), *(int*)(end - 4)) = (65536, -131072);
        *(ulong*)region = 2 << 2;
        Assert.Equal(0L, s.Call("Drawing", "prepare", s.Table, w.Device, w.Drawing, 0, s.Room(encoded), encoded.Length, bytes, s.Room(schema)), "prepare");
        Assert.True(w.Begin(), "begin");
        Assert.Equal(0L, s.Call("Drawing", "execute", s.Table, w.Device, w.Drawing, w.Gpu.At("view"), 0, region, (2 << 16) + 32768), "draw");
        Assert.True(w.Present(), "present");
        var pushed = s.Lines.Single(l => l.StartsWith("vkCmdPushConstants(", StringComparison.Ordinal));
        Assert.True(pushed.Contains("32 bytes 0000003f000080bf", StringComparison.Ordinal), $"halfway to (1, -2) is (0.5, -1), got {pushed}");
    }

    [Law("gpu/window-and-view")]
    public static void WindowAndView() {
        using var w = new Window();
        Assert.Equal(0L, w.Prepare(), "prepare");
        Assert.True(w.Target() && w.Begin(), "both targets");
        w.Draw("view", 7);
        w.Driver.Call("Drawing", "begin_view", w.Device, w.Drawing);
        w.Draw("drawing.offscreen.view", 8);
        Assert.True(w.Driver.Call("Drawing", "end_view", w.Device, w.Drawing) != 0, "readback");
        Assert.True(w.Present(), "present window");
        Assert.Equal(7UL << 16, w.Gpu["pacer.records[1].world"], "the window's time is its own");
    }

    [Law("gpu/offscreen-failed")]
    public static void OffscreenFailed() {
        using var w = new Window();
        var before = w.Driver.Objects;
        foreach (var call in new[] { "vkBindImageMemory", "vkCreateImageView", "vkCreateBuffer", "vkAllocateMemory", "vkBindBufferMemory", "vkMapMemory" }) {
            w.Driver.Fail = call;
            Assert.True(!w.Target(), call);
            Assert.Equal(before, w.Driver.Objects, $"release the partial target after {call}");
        }
        Assert.True(w.Target(), "one target works after the failures");
        Assert.True(!w.Target(), "a second does not overwrite the first");
    }

    [Law("gpu/prepare-failed")]
    public static void PrepareFailed() {
        using var w = new Window(resources: true);
        foreach (var call in new[] { "vkCreateImage", "vkAllocateMemory", "vkBindImageMemory", "vkCreateImageView" }) {
            w.Driver.After = 1;
            w.Driver.Fail = call;
            Assert.Equal(8L, w.Prepare(), call);
            Assert.Equal(0UL, w.Gpu["drawing.programs[0].groups"], $"release partial allocations after {call}");
        }
        Assert.Equal(0L, w.Prepare(), "the slot is usable");
    }

    [Law("gpu/open-failed")]
    public static void OpenFailed() {
        foreach (var call in new[] { "vkCreateInstance", "vkEnumeratePhysicalDevices", "vkCreateDevice", "vkGetPhysicalDeviceSurfaceFormatsKHR", "vkCreateCommandPool",
            "vkAllocateCommandBuffers", "vkCreateSemaphore", "vkCreateFence", "vkGetPhysicalDeviceSurfaceCapabilitiesKHR", "vkCreateSwapchainKHR", "vkGetSwapchainImagesKHR", "vkCreateImageView" }) {
            using var s = new GpuStandIn(new()) { Fail = call, After = call == "vkCreateFence" ? 34 : 0 };
            var area = s.Room((int)s.Call("Frames", "room"));
            Assert.Equal(0L, s.Call("Frames", "open", s.Table, area, 0) & 1, $"opening fails at {call}");
            Assert.Equal(0, s.Objects, $"release everything after {call}");
            int Count(string name) => s.Lines.Count(l => l.StartsWith(name + "(", StringComparison.Ordinal));
            Assert.Equal(call == "vkCreateInstance" ? 0 : 1, Count("vkDestroyInstance"), $"instance after {call}");
            Assert.Equal(call == "vkCreateInstance" ? 0 : 1, Count("vkDestroySurfaceKHR"), $"surface after {call}");
            Assert.Equal(Count("vkGetDeviceQueue"), Count("vkDestroyDevice"), $"device after {call}");
        }
    }

    /// <summary>The window's memory is the node's to release once finish says done, so it says so only when the frame thread and then the swapchain
    /// worker have ended, however often it is asked, and until then gives nothing up.</summary>
    [Law("gpu/finish-waits")]
    public static void FinishWaits() {
        using var s = new GpuStandIn(new());
        var area = s.Room((int)s.Call("Frames", "room"));
        Assert.Equal(1L, s.Call("Frames", "open", s.Table, area, 0) & 1, "open");
        var (quit, made) = (new Places(area, new Layouts(GpuStandIn.Compiled, "Frames", "Area")), s.Objects);
        long Finish() => s.Call("Frames", "finish", s.Table, area, 0, 2) & 1;
        foreach (var ended in new[] { 0, 0, 1, 1 }) {
            if (ended == 1 && quit["left"] == 0) {
                s.Call("Frames", "ended", area);
            }
            Assert.Equal((0L, (ulong)ended, made), (Finish(), quit["quit"], s.Objects), $"with {ended} of 2 ended: not done, the worker asked to end only after the frame, and all still held");
        }
        Assert.Equal(4, s.Lines.Count(l => l.StartsWith("log NOD19", StringComparison.Ordinal)), "each time it says so");
        s.Call("Frames", "ended", area);
        Assert.Equal((1L, 0), (Finish(), s.Objects), "both have ended: done, and nothing is left");
    }

    /// <summary>Which statistics of a pipeline refuse it (spec/frame.md §2, FRM02), each among others that do not: RADV's and NVIDIA's names for what a
    /// shader spilled, where they are not zero in their own format, and no name that only looks like them.</summary>
    [Law("gpu/spill-names")]
    public static void SpillNames() {
        const uint Bool = 0, Whole = 2, Float = 3;
        using var s = new GpuStandIn(new());
        foreach (var (name, format, value, said) in new (string, uint, ulong, string?)[] {
            ("Spilled SGPRs", Whole, 4UL, "4"), ("Spilled VGPRs", Whole, 12, "12"), ("Scratch size", Whole, 1024, "1024"), ("Stack Size", Whole, 64, "64"), ("Stack Size", Bool, 1UL | (7UL << 32), "1"),
            ("Scratch size", Float, 1, "1 (float64 bits)"), ("Scratch size", Float, 1UL << 63, null), ("Stack Size", Bool, 7UL << 32, null), ("Spilled SGPRs", Whole, 0, null), ("Local Memory Size", Whole, 68719476736, null),
            ("SGPRs", Whole, 108, null), ("Spill-free waves", Whole, 9, null), ("Stack frames", Whole, 2, null), ("Stack size", Whole, 2, null),
        }) {
            var table = s.Room(3 * 544);                         // VkPipelineExecutableStatisticKHR: name at 16, format at 528, value at 536
            foreach (var (i, (n, f, v)) in new (string, uint, ulong)[] { ("Scratch size", Whole, 0UL), (name, format, value), ("VGPRs", Whole, 16UL) }.Index()) {
                var at = table + (544 * i);
                System.Text.Encoding.ASCII.GetBytes(n).CopyTo(new Span<byte>((void*)(at + 16), 256));
                (*(int*)at, *(uint*)(at + 528), *(ulong*)(at + 536)) = (1000269004, f, v);
            }
            s.Lines.Clear();
            Assert.Equal(said is null ? 0L : 1, s.Call("Drawing", "refused_statistics", s.Table, table, 3, 5, s.Room("Stand-in GPU\0"u8)), $"{name} = {value}");
            Assert.Equal(said is null ? "" : $"log FRM02: pipeline 5 on Stand-in GPU reports {name} = {said}: it spills, which ACO has miscompiled; simplify the pass or split it", string.Join(" | ", s.Lines), $"what is said of {name} = {value}");
        }
    }
}
