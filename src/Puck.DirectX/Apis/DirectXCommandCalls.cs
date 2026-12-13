using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.Abstractions.Memory;
using Puck.DirectX.Interfaces;
using Puck.DirectX.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D12;

namespace Puck.DirectX.Apis;

/// <summary>Answers the Direct3D 12 calls a device removal reaches with their <c>HRESULT</c>: creating a command
/// allocator, a command list and a committed resource, mapping a resource, resetting and closing a command list,
/// signalling a queue and waiting on a fence. A removed device fails each of them with <c>DXGI_ERROR_DEVICE_REMOVED</c>,
/// <c>_RESET</c> or <c>_HUNG</c>, which is an answer to translate, never an exception from the generated
/// wrapper.</summary>
public unsafe partial interface IDirectXCommandCalls {
    /// <summary>Asks <c>ID3D12Device::CreateCommandAllocator</c>.</summary>
    /// <param name="type">The command list type the allocator serves.</param>
    /// <param name="allocator">Receives the allocator on success, owned by the caller.</param>
    /// <returns>The call's result.</returns>
    HRESULT CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE type, ID3D12CommandAllocator** allocator);
    /// <summary>Asks <c>ID3D12Device::CreateCommandList</c> on node zero with no initial pipeline state; the list is
    /// created open for recording.</summary>
    /// <param name="type">The command list type.</param>
    /// <param name="allocator">The allocator the list records into.</param>
    /// <param name="commandList">Receives the list on success, owned by the caller.</param>
    /// <returns>The call's result.</returns>
    HRESULT CreateCommandList(D3D12_COMMAND_LIST_TYPE type, ID3D12CommandAllocator* allocator, ID3D12GraphicsCommandList** commandList);
    /// <summary>Asks <c>ID3D12Device::CreateCommittedResource</c>.</summary>
    /// <param name="heapProperties">The heap the resource lives on.</param>
    /// <param name="heapFlags">The heap's flags.</param>
    /// <param name="description">The resource's description.</param>
    /// <param name="initialState">The state it is created in.</param>
    /// <param name="clearValue">The optimized clear value, or <see langword="null"/>.</param>
    /// <param name="resource">Receives the resource on success, owned by the caller.</param>
    /// <returns>The call's result.</returns>
    HRESULT CreateCommittedResource(D3D12_HEAP_PROPERTIES* heapProperties, D3D12_HEAP_FLAGS heapFlags, D3D12_RESOURCE_DESC* description, D3D12_RESOURCE_STATES initialState, D3D12_CLEAR_VALUE* clearValue, ID3D12Resource** resource);
    /// <summary>Asks <c>ID3D12Resource::Map</c> for subresource zero, reading nothing.</summary>
    /// <param name="resource">The resource mapped.</param>
    /// <param name="data">Receives the mapped pointer on success.</param>
    /// <returns>The call's result.</returns>
    HRESULT Map(ID3D12Resource* resource, void** data);
    /// <summary>Asks <c>ID3D12CommandAllocator::Reset</c>.</summary>
    /// <param name="allocator">The allocator reset.</param>
    /// <returns>The call's result.</returns>
    HRESULT ResetAllocator(ID3D12CommandAllocator* allocator);
    /// <summary>Asks <c>ID3D12GraphicsCommandList::Reset</c> with no initial pipeline state.</summary>
    /// <param name="commandList">The command list reset.</param>
    /// <param name="allocator">The allocator the list records into.</param>
    /// <returns>The call's result.</returns>
    HRESULT ResetList(ID3D12GraphicsCommandList* commandList, ID3D12CommandAllocator* allocator);
    /// <summary>Asks <c>ID3D12GraphicsCommandList::Close</c>.</summary>
    /// <param name="commandList">The command list closed.</param>
    /// <returns>The call's result.</returns>
    HRESULT Close(ID3D12GraphicsCommandList* commandList);
    /// <summary>Asks <c>ID3D12CommandQueue::Signal</c>.</summary>
    /// <param name="queue">The queue that signals.</param>
    /// <param name="fence">The fence signalled.</param>
    /// <param name="value">The value the fence is set to once the queue reaches the signal.</param>
    /// <returns>The call's result.</returns>
    HRESULT Signal(ID3D12CommandQueue* queue, ID3D12Fence* fence, ulong value);
    /// <summary>Asks <c>ID3D12CommandQueue::Wait</c>.</summary>
    /// <param name="queue">The queue whose later work waits.</param>
    /// <param name="fence">The fence waited on, which may be shared with another device.</param>
    /// <param name="value">The value the queue waits for the fence to reach.</param>
    /// <returns>The call's result.</returns>
    HRESULT QueueWait(ID3D12CommandQueue* queue, ID3D12Fence* fence, ulong value);
    /// <summary>Reads <c>ID3D12Fence::GetCompletedValue</c>; a removed device reads <c>UINT64_MAX</c>.</summary>
    /// <param name="fence">The fence read.</param>
    /// <returns>The fence's completed value.</returns>
    ulong CompletedValue(ID3D12Fence* fence);
    /// <summary>Asks <c>ID3D12Fence::SetEventOnCompletion</c>.</summary>
    /// <param name="fence">The fence waited on.</param>
    /// <param name="value">The value the event waits for.</param>
    /// <param name="fenceEvent">The event set when the fence reaches <paramref name="value"/>.</param>
    /// <returns>The call's result.</returns>
    HRESULT SetEventOnCompletion(ID3D12Fence* fence, ulong value, HANDLE fenceEvent);
    /// <summary>Reads <c>ID3D12Device::GetDeviceRemovedReason</c>, the result that explains a removal
    /// (<c>DXGI_ERROR_DEVICE_HUNG</c> for a GPU timeout, <c>DXGI_ERROR_DRIVER_INTERNAL_ERROR</c> for invalid work or a
    /// page fault); <c>S_OK</c> while the device is healthy.</summary>
    /// <returns>The removal reason.</returns>
    HRESULT DeviceRemovedReason();
}
/// <summary>A device's own command calls, through each interface's vtable slot rather than the generated wrapper,
/// which throws a <c>COMException</c> the host's device-loss recovery never sees.</summary>
/// <param name="device">The device whose objects are called and whose removal reason is read; it stays owned by the
/// caller.</param>
[SupportedOSPlatform("windows10.0.10240")]
public readonly unsafe partial struct DirectXDeviceCommandCalls(ID3D12Device* device) : IDirectXCommandCalls {
    // The slots count IUnknown's three methods, ID3D12Object's four and ID3D12DeviceChild's one; a command list adds
    // ID3D12CommandList's GetType before its own methods. The device's own slots follow IUnknown's and ID3D12Object's,
    // in the order DirectXConstants' device slots (CheckFeatureSupport 13, GetDeviceRemovedReason 37) are counted.
    private const int AllocatorResetSlot = 8;
    private const int DeviceCreateCommandAllocatorSlot = 9;
    private const int DeviceCreateCommandListSlot = 12;
    private const int DeviceCreateCommittedResourceSlot = 27;
    private const int FenceCompletedValueSlot = 8;
    private const int FenceSetEventSlot = 9;
    private const int ListCloseSlot = 9;
    private const int ListResetSlot = 10;
    private const int QueueSignalSlot = 14;
    private const int QueueWaitSlot = 15;
    private const int ResourceMapSlot = 8;

    /// <summary>Creates the calls for a device context's current device.</summary>
    /// <param name="deviceContext">The context whose device is called.</param>
    /// <returns>The calls.</returns>
    public static DirectXDeviceCommandCalls Of(IDirectXDeviceContext deviceContext) {
        ArgumentNullException.ThrowIfNull(deviceContext);

        return new DirectXDeviceCommandCalls(device: ((ID3D12Device*)deviceContext.Device.Handle));
    }

    private static void** VtableOf(void* instance) => *((void***)instance);

    /// <inheritdoc/>
    public HRESULT CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE type, ID3D12CommandAllocator** allocator) {
        var iid = ID3D12CommandAllocator.IID_Guid;

        return ((delegate* unmanaged[Stdcall]<ID3D12Device*, D3D12_COMMAND_LIST_TYPE, Guid*, void**, HRESULT>)VtableOf(instance: device)[DeviceCreateCommandAllocatorSlot])(
            device,
            type,
            &iid,
            ((void**)allocator)
        );
    }
    /// <inheritdoc/>
    public HRESULT CreateCommandList(D3D12_COMMAND_LIST_TYPE type, ID3D12CommandAllocator* allocator, ID3D12GraphicsCommandList** commandList) {
        var iid = ID3D12GraphicsCommandList.IID_Guid;

        return ((delegate* unmanaged[Stdcall]<ID3D12Device*, uint, D3D12_COMMAND_LIST_TYPE, ID3D12CommandAllocator*, ID3D12PipelineState*, Guid*, void**, HRESULT>)VtableOf(instance: device)[DeviceCreateCommandListSlot])(
            device,
            0U,
            type,
            allocator,
            null,
            &iid,
            ((void**)commandList)
        );
    }
    /// <inheritdoc/>
    public HRESULT CreateCommittedResource(D3D12_HEAP_PROPERTIES* heapProperties, D3D12_HEAP_FLAGS heapFlags, D3D12_RESOURCE_DESC* description, D3D12_RESOURCE_STATES initialState, D3D12_CLEAR_VALUE* clearValue, ID3D12Resource** resource) {
        var iid = ID3D12Resource.IID_Guid;

        return ((delegate* unmanaged[Stdcall]<ID3D12Device*, D3D12_HEAP_PROPERTIES*, D3D12_HEAP_FLAGS, D3D12_RESOURCE_DESC*, D3D12_RESOURCE_STATES, D3D12_CLEAR_VALUE*, Guid*, void**, HRESULT>)VtableOf(instance: device)[DeviceCreateCommittedResourceSlot])(
            device,
            heapProperties,
            heapFlags,
            description,
            initialState,
            clearValue,
            &iid,
            ((void**)resource)
        );
    }
    /// <inheritdoc/>
    public HRESULT Map(ID3D12Resource* resource, void** data) =>
        ((delegate* unmanaged[Stdcall]<ID3D12Resource*, uint, D3D12_RANGE*, void**, HRESULT>)VtableOf(instance: resource)[ResourceMapSlot])(
            resource,
            0U,
            null,
            data
        );
    /// <inheritdoc/>
    public HRESULT ResetAllocator(ID3D12CommandAllocator* allocator) =>
        ((delegate* unmanaged[Stdcall]<ID3D12CommandAllocator*, HRESULT>)VtableOf(instance: allocator)[AllocatorResetSlot])(allocator);
    /// <inheritdoc/>
    public HRESULT ResetList(ID3D12GraphicsCommandList* commandList, ID3D12CommandAllocator* allocator) =>
        ((delegate* unmanaged[Stdcall]<ID3D12GraphicsCommandList*, ID3D12CommandAllocator*, ID3D12PipelineState*, HRESULT>)VtableOf(instance: commandList)[ListResetSlot])(
            commandList,
            allocator,
            null
        );
    /// <inheritdoc/>
    public HRESULT Close(ID3D12GraphicsCommandList* commandList) =>
        ((delegate* unmanaged[Stdcall]<ID3D12GraphicsCommandList*, HRESULT>)VtableOf(instance: commandList)[ListCloseSlot])(commandList);
    /// <inheritdoc/>
    public HRESULT Signal(ID3D12CommandQueue* queue, ID3D12Fence* fence, ulong value) =>
        ((delegate* unmanaged[Stdcall]<ID3D12CommandQueue*, ID3D12Fence*, ulong, HRESULT>)VtableOf(instance: queue)[QueueSignalSlot])(
            queue,
            fence,
            value
        );
    /// <inheritdoc/>
    public HRESULT QueueWait(ID3D12CommandQueue* queue, ID3D12Fence* fence, ulong value) =>
        ((delegate* unmanaged[Stdcall]<ID3D12CommandQueue*, ID3D12Fence*, ulong, HRESULT>)VtableOf(instance: queue)[QueueWaitSlot])(
            queue,
            fence,
            value
        );
    /// <inheritdoc/>
    public ulong CompletedValue(ID3D12Fence* fence) =>
        ((delegate* unmanaged[Stdcall]<ID3D12Fence*, ulong>)VtableOf(instance: fence)[FenceCompletedValueSlot])(fence);
    /// <inheritdoc/>
    public HRESULT SetEventOnCompletion(ID3D12Fence* fence, ulong value, HANDLE fenceEvent) =>
        ((delegate* unmanaged[Stdcall]<ID3D12Fence*, ulong, HANDLE, HRESULT>)VtableOf(instance: fence)[FenceSetEventSlot])(
            fence,
            value,
            fenceEvent
        );
    /// <inheritdoc/>
    public HRESULT DeviceRemovedReason() =>
        ((delegate* unmanaged[Stdcall]<ID3D12Device*, HRESULT>)VtableOf(instance: device)[DirectXConstants.GetDeviceRemovedReasonSlot])(device);
}
/// <summary>
/// The Direct3D 12 calls a device removal reaches, each through <see cref="IDirectXCommandCalls"/> and checked by
/// <see cref="HResultExtensions.ThrowIfFailed{TCalls}(HRESULT, TCalls, string)"/>: a removal result becomes
/// <see cref="DeviceLostException"/> carrying the device's removal reason, and any other failure a
/// <see cref="DirectXException"/>.
/// <para>A drain on the way to releasing objects is the one exception, by rule: <see cref="Drain"/> treats a removal as
/// drained. A removed device executes nothing further and its fences read complete, so no object a release frees is
/// still in use, and a release that threw would leave the objects held on the device whose teardown then names them as
/// leaked. Every release path drains through <see cref="Drain"/>; every frame path waits through
/// <see cref="SignalAndWait"/>, which throws so the host's recovery sees the loss.</para>
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public static unsafe partial class DirectXCommandCalls {
    /// <summary>Creates a command allocator and a command list recording into it, the list open for recording. When the
    /// list's creation fails the allocator is released before the failure propagates.</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="type">The command list type.</param>
    /// <param name="allocator">Receives the allocator, owned by the caller.</param>
    /// <returns>The command list, owned by the caller.</returns>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">A creation failed for another reason.</exception>
    public static ID3D12GraphicsCommandList* CreateCommandList<TCalls>(TCalls calls, D3D12_COMMAND_LIST_TYPE type, out ID3D12CommandAllocator* allocator) where TCalls : IDirectXCommandCalls {
        ID3D12CommandAllocator* created = null;
        ID3D12GraphicsCommandList* commandList = null;

        calls.CreateCommandAllocator(
            allocator: &created,
            type: type
        ).ThrowIfFailed(
            calls: calls,
            operation: "ID3D12Device::CreateCommandAllocator"
        );

        try {
            calls.CreateCommandList(
                allocator: created,
                commandList: &commandList,
                type: type
            ).ThrowIfFailed(
                calls: calls,
                operation: "ID3D12Device::CreateCommandList"
            );
        } catch {
            if (created is not null) {
                _ = created->Release();
            }

            throw;
        }

        allocator = created;

        return commandList;
    }
    /// <summary>Creates a committed resource.</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="heapProperties">The heap the resource lives on.</param>
    /// <param name="heapFlags">The heap's flags.</param>
    /// <param name="description">The resource's description.</param>
    /// <param name="initialState">The state it is created in.</param>
    /// <param name="clearValue">The optimized clear value, or <see langword="null"/>.</param>
    /// <param name="grant">The ledger's grant for the resource's memory (<see cref="DirectXDeviceMemory.Admit"/>), which a
    /// failed creation hands back; <see langword="null"/> when nothing was asked.</param>
    /// <returns>The resource, owned by the caller.</returns>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="GpuMemoryRefusedException">The device had no memory for the resource, and a grant was given.</exception>
    /// <exception cref="DirectXException">The creation failed for another reason.</exception>
    public static ID3D12Resource* CreateCommittedResource<TCalls>(TCalls calls, in D3D12_HEAP_PROPERTIES heapProperties, D3D12_HEAP_FLAGS heapFlags, in D3D12_RESOURCE_DESC description, D3D12_RESOURCE_STATES initialState, D3D12_CLEAR_VALUE? clearValue, GpuMemoryGrant? grant = null) where TCalls : IDirectXCommandCalls {
        ID3D12Resource* resource = null;
        var heap = heapProperties;
        var resourceDescription = description;
        var clear = clearValue.GetValueOrDefault();

        DirectXDeviceMemory.Settle(
            calls: calls,
            grant: grant,
            operation: "ID3D12Device::CreateCommittedResource",
            result: calls.CreateCommittedResource(
                clearValue: (clearValue.HasValue
                    ? &clear
                    : null),
                description: &resourceDescription,
                heapFlags: heapFlags,
                heapProperties: &heap,
                initialState: initialState,
                resource: &resource
            )
        );

        return resource;
    }
    /// <summary>Maps subresource zero of a resource for writing and lists the view under the resource in
    /// <see cref="HostMappedViews"/>, named by its family, until the resource's release
    /// (<see cref="DirectXDeviceMemory.CountReleased"/>) ends it: the one door through which the backend maps host
    /// memory.</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="resource">The resource mapped.</param>
    /// <param name="sizeBytes">The bytes the resource spans.</param>
    /// <param name="family">The family the ledger charges the resource to.</param>
    /// <returns>The mapped pointer.</returns>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">The map failed for another reason.</exception>
    public static void* Map<TCalls>(TCalls calls, ID3D12Resource* resource, ulong sizeBytes, string family) where TCalls : IDirectXCommandCalls {
        void* mapped = null;

        calls.Map(
            data: &mapped,
            resource: resource
        ).ThrowIfFailed(
            calls: calls,
            operation: "ID3D12Resource::Map"
        );
        HostMappedViews.Add(address: ((nint)mapped), bytes: checked((long)sizeBytes), key: ((nint)resource), name: family);

        return mapped;
    }
    /// <summary>Resets an allocator and the command list that records into it, opening the list for recording.</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="allocator">The allocator reset.</param>
    /// <param name="commandList">The command list reset onto <paramref name="allocator"/>.</param>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">A reset failed for another reason.</exception>
    public static void Reset<TCalls>(TCalls calls, ID3D12CommandAllocator* allocator, ID3D12GraphicsCommandList* commandList) where TCalls : IDirectXCommandCalls {
        calls.ResetAllocator(allocator: allocator).ThrowIfFailed(
            calls: calls,
            operation: "ID3D12CommandAllocator::Reset"
        );
        calls.ResetList(
            allocator: allocator,
            commandList: commandList
        ).ThrowIfFailed(
            calls: calls,
            operation: "ID3D12GraphicsCommandList::Reset"
        );
    }
    /// <summary>Closes a command list.</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="commandList">The command list closed.</param>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">The close failed for another reason, such as an invalid recording.</exception>
    public static void Close<TCalls>(TCalls calls, ID3D12GraphicsCommandList* commandList) where TCalls : IDirectXCommandCalls =>
        calls.Close(commandList: commandList).ThrowIfFailed(
            calls: calls,
            operation: "ID3D12GraphicsCommandList::Close"
        );
    /// <summary>Queues the signal of a counted fence's next value, and only once the signal is on the queue hands the value
    /// out and advances the count. The one door through which a fence's value becomes one a wait may name: a value is
    /// waited for only after the call that queues its signal succeeded, so no wait sleeps on a value a refused signal
    /// never set, and a refused signal leaves the count where it was. Every counted fence on the device's queues signals
    /// through it (the submission fence, an exportable image's fence, <see cref="SignalAndWait"/> and <see cref="Drain"/>,
    /// and through <see cref="SignalNextOrDrain"/> the compositor's frame fence and a reserved buffer's release fence,
    /// whose refused signal drains the queue); <see cref="Signal"/> remains for a
    /// value another counter hands out (<see cref="GpuQueueTimeline"/>, which returns a value only from a signal that
    /// succeeded).</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="queue">The queue that signals.</param>
    /// <param name="fence">The fence signalled.</param>
    /// <param name="next">The next value to signal; advanced by one once the signal is queued.</param>
    /// <returns>The value queued, which the fence reaches once the queue passes the signal.</returns>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">The signal failed for another reason.</exception>
    public static ulong SignalNext<TCalls>(TCalls calls, ID3D12CommandQueue* queue, ID3D12Fence* fence, ref ulong next) where TCalls : IDirectXCommandCalls {
        var value = next;

        Signal(
            calls: calls,
            fence: fence,
            queue: queue,
            value: value
        );
        next = (value + 1UL);

        return value;
    }
    /// <summary>Queues the signal of a counted fence's next value behind work already on the queue
    /// (<see cref="SignalNext"/>), for a caller whose objects that work uses are reused or freed once the value passes.
    /// When the queue refuses the signal for a reason other than a removal, no value will ever prove that work done, so
    /// <paramref name="drainQueue"/> blocks until the queue has finished everything put on it, after which the caller may
    /// reuse or free those objects, and the signal's failure then propagates. The one door for that refusal on Direct3D
    /// 12, as <see cref="GpuBatchedSubmissionFence"/>'s arming is for a submission fence. A removal is not drained: a
    /// removed device runs nothing further, and its teardown releases what the work used.</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <typeparam name="TState">The state <paramref name="drainQueue"/> reads.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="queue">The queue that signals.</param>
    /// <param name="fence">The fence signalled.</param>
    /// <param name="next">The next value to signal; advanced by one once the signal is queued.</param>
    /// <param name="state">The state handed to <paramref name="drainQueue"/>.</param>
    /// <param name="drainQueue">Blocks until <paramref name="queue"/> has finished everything put on it (the device
    /// context's <see cref="IGpuDeviceContext.WaitIdle"/>), then frees what the refused value was to cover; called only
    /// on a refusal. A failure it throws propagates in place of the signal's, and nothing after its throw is freed.</param>
    /// <returns>The value queued, which the fence reaches once the queue passes the signal.</returns>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">The signal failed for another reason, and the queue was drained.</exception>
    public static ulong SignalNextOrDrain<TCalls, TState>(TCalls calls, ID3D12CommandQueue* queue, ID3D12Fence* fence, ref ulong next, TState state, Action<TState> drainQueue) where TCalls : IDirectXCommandCalls {
        try {
            return SignalNext(
                calls: calls,
                fence: fence,
                next: ref next,
                queue: queue
            );
        } catch (DirectXException) {
            drainQueue(state);

            throw;
        }
    }
    /// <summary>Queues a fence signal, counted in <see cref="GpuQueueWork"/> under the calling thread's category. A counted
    /// fence signals through <see cref="SignalNext"/> instead, so a refused signal never leaves a value pending.</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="queue">The queue that signals.</param>
    /// <param name="fence">The fence signalled.</param>
    /// <param name="value">The value the fence is set to.</param>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">The signal failed for another reason.</exception>
    public static void Signal<TCalls>(TCalls calls, ID3D12CommandQueue* queue, ID3D12Fence* fence, ulong value) where TCalls : IDirectXCommandCalls {
        GpuQueueWork.Process.Signal();
        calls.Signal(
            fence: fence,
            queue: queue,
            value: value
        ).ThrowIfFailed(
            calls: calls,
            operation: "ID3D12CommandQueue::Signal"
        );
    }
    /// <summary>Queues a GPU-side wait: work the queue executes after the call starts only once the fence reaches the
    /// value, which another device may signal. Nothing blocks on the CPU.</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="queue">The queue whose later work waits.</param>
    /// <param name="fence">The fence waited on.</param>
    /// <param name="value">The value waited for.</param>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">The wait failed for another reason.</exception>
    public static void QueueWait<TCalls>(TCalls calls, ID3D12CommandQueue* queue, ID3D12Fence* fence, ulong value) where TCalls : IDirectXCommandCalls =>
        calls.QueueWait(
            fence: fence,
            queue: queue,
            value: value
        ).ThrowIfFailed(
            calls: calls,
            operation: "ID3D12CommandQueue::Wait"
        );
    /// <summary>Blocks until a fence reaches a value, however long the device takes (<see cref="GpuFenceWait"/>): only the
    /// device's own removal ends the wait early.</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="fence">The fence waited on.</param>
    /// <param name="fenceEvent">The auto-reset event the wait blocks on; nothing else may be waiting on it.</param>
    /// <param name="value">The value waited for.</param>
    /// <exception cref="DeviceLostException">The device was removed, before or during the wait.</exception>
    /// <exception cref="DirectXException">Arming the event failed for another reason.</exception>
    public static void Wait<TCalls>(TCalls calls, ID3D12Fence* fence, HANDLE fenceEvent, ulong value) where TCalls : IDirectXCommandCalls {
        if (Reached(calls: calls, fence: fence, value: value)) {
            return;
        }

        calls.SetEventOnCompletion(
            fence: fence,
            fenceEvent: fenceEvent,
            value: value
        ).ThrowIfFailed(
            calls: calls,
            operation: "ID3D12Fence::SetEventOnCompletion"
        );
        WaitArmed(
            calls: calls,
            fence: fence,
            fenceEvent: fenceEvent,
            value: value
        );
    }
    /// <summary>Signals a fence on a queue and blocks until the queue reaches it: every submission before the call has
    /// completed when it returns. A frame path's wait.</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="queue">The queue drained.</param>
    /// <param name="fence">The fence signalled.</param>
    /// <param name="fenceEvent">The event the wait blocks on.</param>
    /// <param name="fenceValue">The next value to signal; advanced by one.</param>
    /// <exception cref="DeviceLostException">The device was removed.</exception>
    /// <exception cref="DirectXException">A call failed for another reason.</exception>
    public static void SignalAndWait<TCalls>(TCalls calls, ID3D12CommandQueue* queue, ID3D12Fence* fence, HANDLE fenceEvent, ref ulong fenceValue) where TCalls : IDirectXCommandCalls =>
        Wait(
            calls: calls,
            fence: fence,
            fenceEvent: fenceEvent,
            value: SignalNext(
                calls: calls,
                fence: fence,
                next: ref fenceValue,
                queue: queue
            )
        );
    /// <summary>Drains a queue before its objects are released: <see cref="SignalAndWait"/>, except that a removed
    /// device counts as drained (see the class remarks for the rule). A device that is only slow is waited for, however
    /// long it takes, since its queue may still read the objects the caller releases next.</summary>
    /// <typeparam name="TCalls">The calls' answerer.</typeparam>
    /// <param name="calls">The calls.</param>
    /// <param name="queue">The queue drained.</param>
    /// <param name="fence">The fence signalled.</param>
    /// <param name="fenceEvent">The event the wait blocks on.</param>
    /// <param name="fenceValue">The next value to signal; advanced by one when the signal is queued.</param>
    /// <returns><see langword="false"/> when the device was removed and the queue was not drained.</returns>
    /// <exception cref="DirectXException">A call failed for a reason other than a removal.</exception>
    public static bool Drain<TCalls>(TCalls calls, ID3D12CommandQueue* queue, ID3D12Fence* fence, HANDLE fenceEvent, ref ulong fenceValue) where TCalls : IDirectXCommandCalls {
        try {
            SignalAndWait(
                calls: calls,
                fence: fence,
                fenceEvent: fenceEvent,
                fenceValue: ref fenceValue,
                queue: queue
            );
        } catch (DeviceLostException) {
            // A removed device counts as drained: it runs nothing further, so the teardown that called releases its
            // objects. Every call the drain makes translates a removal into this one exception.
            return false;
        }

        return true;
    }
    /// <summary>Blocks on an event for at most <paramref name="slice"/>, the one sleep every Direct3D 12 fence wait takes
    /// (<see cref="GpuFenceWait"/>'s slices and the shared watcher's). A wait the operating system refuses
    /// (<c>WAIT_FAILED</c>: a closed or invalid handle) throws rather than reading as a slice that passed, which would
    /// spin the wait unslept.</summary>
    /// <param name="fenceEvent">The event slept on.</param>
    /// <param name="slice">The longest the call may block; rounded up to a whole millisecond, at least one, except that
    /// a zero slice (the wait door's first try) polls.</param>
    /// <exception cref="DirectXException"><c>WaitForSingleObject</c> failed, naming the Win32 error as its
    /// <c>HRESULT</c>.</exception>
    [WaitBinding]
    internal static void Sleep(HANDLE fenceEvent, TimeSpan slice) {
        var milliseconds = ((slice <= TimeSpan.Zero) ? 0U : ((uint)Math.Max(val1: 1.0, val2: Math.Ceiling(a: slice.TotalMilliseconds))));

        if (PInvoke.WaitForSingleObject(dwMilliseconds: milliseconds, hHandle: fenceEvent) == WAIT_EVENT.WAIT_FAILED) {
            throw new DirectXException(
                operation: "WaitForSingleObject",
                result: Marshal.GetHRForLastWin32Error()
            );
        }
    }

    // Reads whether the fence has reached the value. A removed device's fence reads UINT64_MAX, a value no Puck fence
    // signals (DirectXGpuQueueSubmitter renews its fence before its counter reaches it), and is reported as the loss.
    private static bool Reached<TCalls>(TCalls calls, ID3D12Fence* fence, ulong value) where TCalls : IDirectXCommandCalls {
        var completed = calls.CompletedValue(fence: fence);

        return ((completed == ulong.MaxValue)
            ? throw Removed(calls: calls)
            : (completed >= value));
    }
    // Waits out a fence whose event is armed for the value, a slice at a time, until it is reached or the device is
    // removed (GpuFenceWait).
    private static void WaitArmed<TCalls>(TCalls calls, ID3D12Fence* fence, HANDLE fenceEvent, ulong value) where TCalls : IDirectXCommandCalls {
        var slices = new FenceSlices<TCalls>(
            calls: calls,
            fence: fence,
            fenceEvent: fenceEvent,
            value: value
        );

        GpuFenceWait.Until(fence: ref slices, source: "Puck.DirectX");
    }
    private static DeviceLostException Removed<TCalls>(TCalls calls) where TCalls : IDirectXCommandCalls {
        var reason = calls.DeviceRemovedReason().Value;
        var name = HResultExtensions.RemovalReasonName(result: reason);

        return new DeviceLostException(
            message: $"the graphics device was removed (reason 0x{reason:X8}{((name is null) ? string.Empty : $", {name}")}) before a fence reached its value.",
            reasonCode: reason
        );
    }

    // One fence wait's slices: sleeps on the armed event, then reads the fence and, while it is short of the value, the
    // device's removal reason.
    private readonly struct FenceSlices<TCalls>(TCalls calls, ID3D12Fence* fence, HANDLE fenceEvent, ulong value) : IGpuFenceSlices where TCalls : IDirectXCommandCalls {
        public ulong? Completed => calls.CompletedValue(fence: fence);

        public string Describe() => $"d3d12 fence 0x{((nuint)fence):X} for value {value}";
        public bool WaitSlice(TimeSpan slice) {
            // A signalled or timed-out wait needs no reading: the event is set once, when the fence reaches the value or
            // the device is removed, and the fence says which. A refused wait throws.
            DirectXCommandCalls.Sleep(fenceEvent: fenceEvent, slice: slice);

            return (Reached(calls: calls, fence: fence, value: value) || (calls.DeviceRemovedReason().Failed ? throw Removed(calls: calls) : false));
        }
    }
}
