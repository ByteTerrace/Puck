using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>
/// Laws for the one validation-layer rule every verb that boots a World with <c>--debug-layers</c> shares
/// (<see cref="DebugLayerOutput.Verdict"/>): a leg booted with its backend's validation layer fails on a Vulkan validation line,
/// on any Direct3D 12 debug-layer line and on the statement that the layer is not live, naming the first such line,
/// and fails when its World never said its backend's layer is live; the loader's general notices and the layer's own
/// liveness line pass. A leg booted without the layer has no such invariant. The CLI must report even a
/// pipeline-library miss if it reaches stderr.
/// </summary>
public sealed class DebugLayerOutputLawTests {
    // Startup lines recorded from offscreen Puck.World runs with --debug-layers basic.
    private const string Direct3D12Loaded = "[d3d12] debug layer live: the device reports through its info queue (basic)";
    private const string VulkanLive = "[vulkan] validation layer live: the instance reports through its debug messenger (basic: synchronization)";

    // Synthetic failures and loader noise cover paths a healthy device cannot reliably produce.
    private const string Direct3D12Live = "[d3d12-debug] live D3D12 WARNING: Live ID3D12Resource at 0x0000, Refcount: 1";
    private const string Direct3D12Message = "[d3d12-debug] D3D12_MESSAGE_SEVERITY_ERROR: CreateGraphicsPipelineState: the root signature does not match";
    private const string Direct3D12Miss = "[d3d12-debug] D3D12_MESSAGE_SEVERITY_WARNING: LoadPipeline: the name was not found in the library";
    private const string Direct3D12NotLoaded = "[d3d12] debug layer requested but not loaded: the device has no info queue, so nothing is validated";
    private const string LoaderNotice = "[vulkan-debug] general Loader Message: loaderAddLayerProperties: layer json file has no instance extensions";
    private const string VulkanNotLive = "[vulkan] validation layer requested but not live: the instance has no debug messenger, so nothing is reported";
    private const string VulkanValidation = "[vulkan-debug] validation VUID-vkCmdDraw-None-08600: the bound descriptor set was never written";

    // A Vulkan leg's verdict over a World that said its layer is live, then wrote the given lines.
    private static DebugLayerVerdict Verdict(params string[] stderr) => Verdict(backend: "vulkan", stderr: [VulkanLive, .. stderr]);
    private static DebugLayerVerdict Verdict(string backend, string[] stderr) {
        var verdict = DebugLayerOutput.Verdict(backend: backend, debugLayers: true, stderr: ["[world] definition: fixture.world.json (--world)", .. stderr]);

        Assert.NotNull(@object: verdict);

        return verdict.Value;
    }

    [Fact]
    public void AVulkanValidationLineFailsTheLegAndIsNamed() {
        var verdict = Verdict(LoaderNotice, VulkanValidation);

        Assert.False(condition: verdict.Passed);
        Assert.Contains(expectedSubstring: VulkanValidation, actualString: verdict.Detail);
    }
    [Theory]
    [InlineData(Direct3D12Message)]
    [InlineData(Direct3D12Live)]
    [InlineData(Direct3D12Miss)]
    public void AnyDirect3D12DebugLineFailsTheLeg(string message) {
        var verdict = Verdict(backend: "directx", stderr: [Direct3D12Loaded, message]);

        Assert.False(condition: verdict.Passed);
        Assert.Contains(expectedSubstring: message, actualString: verdict.Detail);
    }
    [Fact]
    public void ALayerThatNeverLoadedFailsTheLegBecauseNothingWasValidated() {
        var verdict = Verdict(backend: "directx", stderr: [Direct3D12NotLoaded]);

        Assert.False(condition: verdict.Passed);
        Assert.Contains(expectedSubstring: Direct3D12NotLoaded, actualString: verdict.Detail);
        Assert.Contains(expectedSubstring: VulkanNotLive, actualString: Verdict(backend: "vulkan", stderr: [VulkanNotLive]).Detail);
    }
    /// <summary>A leg booted under the layer passes only when its World said its own backend's layer is live: a leg
    /// whose live line is suppressed fails, naming the line it never saw, because a layer that silently failed to load
    /// reports nothing; another backend's live line does not stand in for it.</summary>
    [Fact]
    public void ALegWhoseLayerNeverSaidItWasLiveFails() {
        var suppressed = Verdict(backend: "vulkan", stderr: [LoaderNotice]);

        Assert.False(condition: suppressed.Passed);
        Assert.Contains(expectedSubstring: DebugLayerOutput.VulkanLivePrefix, actualString: suppressed.Detail);
        Assert.True(condition: Verdict(backend: "vulkan", stderr: [VulkanLive]).Passed);
        Assert.True(condition: Verdict(backend: "directx", stderr: [Direct3D12Loaded]).Passed);
        Assert.False(condition: Verdict(backend: "directx", stderr: [VulkanLive]).Passed);
        Assert.False(condition: Verdict(backend: "vulkan", stderr: [Direct3D12Loaded]).Passed);
        Assert.Throws<ArgumentOutOfRangeException>(testCode: () => DebugLayerOutput.Verdict(backend: "metal", debugLayers: true, stderr: []));
    }
    [Fact]
    public void TheVerdictNamesTheFirstFailingLine() {
        var verdict = Verdict(backend: "directx", stderr: [Direct3D12Loaded, Direct3D12Live, VulkanValidation, Direct3D12Message]);

        Assert.Contains(expectedSubstring: Direct3D12Live, actualString: verdict.Detail);
        Assert.DoesNotContain(expectedSubstring: VulkanValidation, actualString: verdict.Detail);
    }
    [Fact]
    public void LoaderNoticesAndALiveLayerPass() {
        Assert.True(condition: Verdict(LoaderNotice, "[vulkan-debug] performance Validation Performance Warning: a hint").Passed);
        Assert.True(condition: Verdict().Passed);
    }
    [Fact]
    public void ALegBootedWithoutTheLayerHasNoValidationInvariant() {
        Assert.Null(@object: DebugLayerOutput.Verdict(backend: "vulkan", debugLayers: false, stderr: [VulkanValidation, Direct3D12Message, Direct3D12NotLoaded]));
    }
}
