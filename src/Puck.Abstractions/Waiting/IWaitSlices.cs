namespace Puck.Abstractions.Waiting;

/// <summary>
/// One wait the door blocks a bounded slice at a time: a native wait whose own call takes a timeout, such as a Win32
/// handle wait, a GPU fence's or a swap chain's present wait. <see cref="HostWaits"/> drives it
/// (<see cref="HostWaits.Wait{TSlices}"/>, <see cref="HostWaits.OnDevice{TSlices}"/>,
/// <see cref="HostWaits.PaceOn{TSlices}"/>), handing each slice no more than its deadline leaves, so the wait keeps a
/// deadline and a reason like every other. <c>WAIT001</c> lets a native wait entry point be called only inside the door or
/// inside a type implementing this contract, and holds a call to <see cref="WaitSlice"/> outside them as the wait it is.
/// </summary>
public interface IWaitSlices {
    /// <summary>Blocks for at most <paramref name="slice"/> until what is waited on completes; a zero slice polls.</summary>
    /// <param name="slice">The longest the call may block.</param>
    /// <returns>Whether the wait ended: what is waited on completed, or failed in a way the implementation keeps for its
    /// caller to read. A slice that passes without either answers <see langword="false"/>.</returns>
    bool WaitSlice(TimeSpan slice);
}
