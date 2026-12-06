using System.Runtime.Versioning;

using Puck.Abstractions.Gpu;
using Puck.DirectX.Apis;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D12;
using Xunit;

namespace Puck.DirectX.Tests;

/// <summary>Every Direct3D 12 call a device removal reaches is translated at the boundary
/// (<see cref="DirectXCommandCalls"/>): a <c>DXGI_ERROR_DEVICE_REMOVED</c>, <c>_RESET</c> or <c>_HUNG</c> result
/// becomes <see cref="DeviceLostException"/> carrying the device's removal reason, any other failure a
/// <see cref="DirectXException"/> naming the call, and a release path's drain counts a removal as drained. Each call
/// answers through a fake; no device is created.</summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe class DirectXCommandCallsLawTests {
    private static readonly HRESULT DeviceHung = new(value: unchecked((int)0x887A0006));
    private static readonly HRESULT DeviceRemoved = new(value: unchecked((int)0x887A0005));
    private static readonly HRESULT DeviceReset = new(value: unchecked((int)0x887A0007));
    private static readonly HRESULT DriverInternalError = new(value: unchecked((int)0x887A0020));
    private static readonly HRESULT Failure = new(value: unchecked((int)0x80004005));

    /// <summary>The translated calls, each named by the operation its failure reports: the command pool's, the surface
    /// upload's and the readback's allocator and list creates; every committed buffer and texture create; the surface
    /// upload's map, reset pair and close; the buffer factory's and the readback's map; the recorder's reset pair and
    /// close; the queue submitter's, the device context's and the compositor's signal; the queue submitter's wait on a
    /// shared fence; and the fence wait's event.</summary>
    public static TheoryData<string, string> Sites => new() {
        { nameof(IDirectXCommandCalls.TimestampFrequency), "ID3D12CommandQueue::GetTimestampFrequency" },
        { nameof(IDirectXCommandCalls.CreateQueryHeap), "ID3D12Device::CreateQueryHeap" },
        { nameof(IDirectXCommandCalls.CreateCommandAllocator), "ID3D12Device::CreateCommandAllocator" },
        { nameof(IDirectXCommandCalls.CreateCommandList), "ID3D12Device::CreateCommandList" },
        { nameof(IDirectXCommandCalls.CreateCommittedResource), "ID3D12Device::CreateCommittedResource" },
        { nameof(IDirectXCommandCalls.Map), "ID3D12Resource::Map" },
        { nameof(IDirectXCommandCalls.ResetAllocator), "ID3D12CommandAllocator::Reset" },
        { nameof(IDirectXCommandCalls.ResetList), "ID3D12GraphicsCommandList::Reset" },
        { nameof(IDirectXCommandCalls.Close), "ID3D12GraphicsCommandList::Close" },
        { nameof(IDirectXCommandCalls.Signal), "ID3D12CommandQueue::Signal" },
        { nameof(IDirectXCommandCalls.QueueWait), "ID3D12CommandQueue::Wait" },
        { nameof(IDirectXCommandCalls.SetEventOnCompletion), "ID3D12Fence::SetEventOnCompletion" },
    };

    [MemberData(nameof(Sites))]
    [Theory]
    public void ARemovalAtEachCallIsADeviceLossCarryingTheRemovalReason(string call, string operation) {
        foreach (var removal in ((ReadOnlySpan<HRESULT>)[DeviceRemoved, DeviceReset, DeviceHung])) {
            var calls = new FakeCommandCalls {
                Failing = call,
                RemovalReason = DriverInternalError,
                Result = removal,
            };

            var loss = Assert.Throws<DeviceLostException>(testCode: () => Run(
                call: call,
                calls: calls
            ));

            Assert.Equal(
                actual: loss.ReasonCode,
                expected: DriverInternalError.Value
            );
            Assert.Contains(
                actualString: loss.Message,
                expectedSubstring: operation
            );
        }
    }
    [MemberData(nameof(Sites))]
    [Theory]
    public void ARemovalTheDeviceGivesNoReasonForCarriesItsOwnResult(string call, string operation) {
        var calls = new FakeCommandCalls {
            Failing = call,
            RemovalReason = new HRESULT(value: 0),
            Result = DeviceHung,
        };

        var loss = Assert.Throws<DeviceLostException>(testCode: () => Run(
            call: call,
            calls: calls
        ));

        Assert.Equal(
            actual: loss.ReasonCode,
            expected: DeviceHung.Value
        );
        Assert.Contains(
            actualString: loss.Message,
            expectedSubstring: operation
        );
    }
    [MemberData(nameof(Sites))]
    [Theory]
    public void AnyOtherFailureAtEachCallIsADirectXFailureNamingIt(string call, string operation) {
        var calls = new FakeCommandCalls {
            Failing = call,
            RemovalReason = DriverInternalError,
            Result = Failure,
        };

        var failure = Assert.Throws<DirectXException>(testCode: () => Run(
            call: call,
            calls: calls
        ));

        Assert.Equal(
            actual: failure.Result,
            expected: Failure.Value
        );
        Assert.Equal(
            actual: failure.Operation,
            expected: operation
        );
    }
    [Fact]
    public void AReleaseDrainCountsARemovalAsDrained() {
        foreach (var call in ((ReadOnlySpan<string>)[nameof(IDirectXCommandCalls.Signal), nameof(IDirectXCommandCalls.SetEventOnCompletion)])) {
            var calls = new FakeCommandCalls {
                Failing = call,
                RemovalReason = DriverInternalError,
                Result = DeviceRemoved,
            };
            var fenceValue = 1UL;

            var drained = DirectXCommandCalls.Drain(
                calls: calls,
                fence: null,
                fenceEvent: default,
                fenceValue: ref fenceValue,
                queue: null
            );

            Assert.False(condition: drained);
        }
    }
    [Fact]
    public void AReleaseDrainStillRefusesAFailureThatIsNotARemoval() {
        var calls = new FakeCommandCalls {
            Failing = nameof(IDirectXCommandCalls.Signal),
            RemovalReason = DriverInternalError,
            Result = Failure,
        };
        var fenceValue = 1UL;

        var failure = Assert.Throws<DirectXException>(testCode: () => DirectXCommandCalls.Drain(
            calls: calls,
            fence: null,
            fenceEvent: default,
            fenceValue: ref fenceValue,
            queue: null
        ));

        Assert.Equal(
            actual: failure.Result,
            expected: Failure.Value
        );
    }
    [Fact]
    public void AHealthyDrainSignalsOnceAndReturnsDrained() {
        var calls = new FakeCommandCalls();
        var fenceValue = 7UL;

        var drained = DirectXCommandCalls.Drain(
            calls: calls,
            fence: null,
            fenceEvent: default,
            fenceValue: ref fenceValue,
            queue: null
        );

        Assert.True(condition: drained);
        Assert.Equal(
            actual: fenceValue,
            expected: 8UL
        );
        Assert.Equal(
            actual: calls.Signalled,
            expected: 7UL
        );
    }

    private static void Run(string call, FakeCommandCalls calls) {
        var fenceValue = 1UL;

        switch (call) {
            case nameof(IDirectXCommandCalls.TimestampFrequency):
            case nameof(IDirectXCommandCalls.CreateQueryHeap):
                _ = DirectXCommandCalls.CreateTimestampHeap(calls: calls, count: 2, frequency: out _, queue: null);
                break;
            case nameof(IDirectXCommandCalls.CreateCommandAllocator):
            case nameof(IDirectXCommandCalls.CreateCommandList):
                _ = DirectXCommandCalls.CreateCommandList(
                    allocator: out _,
                    calls: calls,
                    type: D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT
                );
                break;
            case nameof(IDirectXCommandCalls.CreateCommittedResource):
                _ = DirectXCommandCalls.CreateCommittedResource(
                    calls: calls,
                    clearValue: null,
                    description: default,
                    heapFlags: D3D12_HEAP_FLAGS.D3D12_HEAP_FLAG_NONE,
                    heapProperties: default,
                    initialState: D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON
                );
                break;
            case nameof(IDirectXCommandCalls.Map):
                _ = DirectXCommandCalls.Map(
                    calls: calls,
                    family: "law",
                    resource: null,
                    sizeBytes: 0UL
                );
                break;
            case nameof(IDirectXCommandCalls.ResetAllocator):
            case nameof(IDirectXCommandCalls.ResetList):
                DirectXCommandCalls.Reset(
                    allocator: null,
                    calls: calls,
                    commandList: null
                );
                break;
            case nameof(IDirectXCommandCalls.Close):
                DirectXCommandCalls.Close(
                    calls: calls,
                    commandList: null
                );
                break;
            case nameof(IDirectXCommandCalls.QueueWait):
                DirectXCommandCalls.QueueWait(
                    calls: calls,
                    fence: null,
                    queue: null,
                    value: 1UL
                );
                break;
            case nameof(IDirectXCommandCalls.Signal):
            case nameof(IDirectXCommandCalls.SetEventOnCompletion):
                DirectXCommandCalls.SignalAndWait(
                    calls: calls,
                    fence: null,
                    fenceEvent: default,
                    fenceValue: ref fenceValue,
                    queue: null
                );
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    actualValue: call,
                    message: "No helper reaches that call.",
                    paramName: nameof(call)
                );
        }
    }

    // Answers S_OK everywhere except the one call named Failing, which answers Result. The fence reads the value last
    // signalled, so a wait returns at once, except when the event arm is the failing call: then it reads incomplete, and
    // the failing arm throws before any event is waited on.
    private sealed class FakeCommandCalls : IDirectXCommandCalls {
        public string? Failing { get; init; }
        public HRESULT RemovalReason { get; init; }
        public HRESULT Result { get; init; }
        public ulong Signalled { get; private set; }

        private HRESULT Answer(string call) => ((call == Failing)
            ? Result
            : new HRESULT(value: 0)
        );

        public HRESULT CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE type, ID3D12CommandAllocator** allocator) => Answer(call: nameof(CreateCommandAllocator));
        public HRESULT CreateCommandList(D3D12_COMMAND_LIST_TYPE type, ID3D12CommandAllocator* allocator, ID3D12GraphicsCommandList** commandList) => Answer(call: nameof(CreateCommandList));
        public HRESULT CreateCommittedResource(D3D12_HEAP_PROPERTIES* heapProperties, D3D12_HEAP_FLAGS heapFlags, D3D12_RESOURCE_DESC* description, D3D12_RESOURCE_STATES initialState, D3D12_CLEAR_VALUE* clearValue, ID3D12Resource** resource) => Answer(call: nameof(CreateCommittedResource));
        public HRESULT TimestampFrequency(ID3D12CommandQueue* queue, ulong* frequency) { *frequency = 1_000_000; return Answer(call: nameof(TimestampFrequency)); }
        public HRESULT CreateQueryHeap(D3D12_QUERY_HEAP_DESC* description, ID3D12QueryHeap** heap) => Answer(call: nameof(CreateQueryHeap));
        public HRESULT Map(ID3D12Resource* resource, void** data) => Answer(call: nameof(Map));
        public HRESULT ResetAllocator(ID3D12CommandAllocator* allocator) => Answer(call: nameof(ResetAllocator));
        public HRESULT ResetList(ID3D12GraphicsCommandList* commandList, ID3D12CommandAllocator* allocator) => Answer(call: nameof(ResetList));
        public HRESULT Close(ID3D12GraphicsCommandList* commandList) => Answer(call: nameof(Close));
        public HRESULT Signal(ID3D12CommandQueue* queue, ID3D12Fence* fence, ulong value) {
            Signalled = value;

            return Answer(call: nameof(Signal));
        }
        public HRESULT QueueWait(ID3D12CommandQueue* queue, ID3D12Fence* fence, ulong value) => Answer(call: nameof(QueueWait));
        public ulong CompletedValue(ID3D12Fence* fence) => ((Failing == nameof(SetEventOnCompletion))
            ? 0UL
            : Signalled
        );
        public HRESULT SetEventOnCompletion(ID3D12Fence* fence, ulong value, HANDLE fenceEvent) => Answer(call: nameof(SetEventOnCompletion));
        public HRESULT DeviceRemovedReason() => RemovalReason;
        public D3D12_RESOURCE_ALLOCATION_INFO AllocationInfo(D3D12_RESOURCE_DESC* description) => throw new NotSupportedException();
        public D3D12_HEAP_PROPERTIES CustomHeapProperties(D3D12_HEAP_TYPE heapType) => throw new NotSupportedException();
        public HRESULT CreateHeap(D3D12_HEAP_DESC* description, ID3D12Heap** heap) => throw new NotSupportedException();
        public HRESULT CreatePlacedResource(ID3D12Heap* heap, ulong offset, D3D12_RESOURCE_DESC* description, D3D12_RESOURCE_STATES initialState, D3D12_CLEAR_VALUE* clearValue, ID3D12Resource** resource) => throw new NotSupportedException();
        public HRESULT CreateReservedResource(D3D12_RESOURCE_DESC* description, D3D12_RESOURCE_STATES initialState, ID3D12Resource** resource) => throw new NotSupportedException();
        public void UpdateTileMappings(ID3D12CommandQueue* queue, ID3D12Resource* resource, ReadOnlySpan<uint> firstTiles, ReadOnlySpan<uint> tileCounts, ID3D12Heap* heap, ReadOnlySpan<uint> heapFirstTiles) => throw new NotSupportedException();
        public void ReleaseHeap(ID3D12Heap* heap) => throw new NotSupportedException();
        public void ReleaseResource(ID3D12Resource* resource) => throw new NotSupportedException();
        public HRESULT Tag(ID3D12Resource* resource, Guid key, long value) => throw new NotSupportedException();
        public bool TryReadTag(ID3D12Resource* resource, Guid key, out long value) => throw new NotSupportedException();
        public bool SetResidencyPriority(void* pageable, GpuResidencyPriority priority) => throw new NotSupportedException();
    }
}
