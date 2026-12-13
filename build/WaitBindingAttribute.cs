#nullable enable

namespace Puck;

/// <summary>
/// Marks a member that binds a native wait entry point (<c>WaitForSingleObject</c>, <c>vkWaitForFences</c>,
/// <c>vkWaitForPresentKHR</c>, <c>vkAcquireNextImageKHR</c>, a platform's high-resolution timer and the like) for managed
/// callers: it blocks for at most the timeout or slice it is handed,
/// and does nothing else that waits. WAIT001 lets the entry point be called inside the mark, and holds every call to the
/// marked member as it would hold the entry point: a call with a constant zero timeout polls and passes, and any other
/// call stands only inside the wait door (<c>HostWaits</c>), inside a type implementing its slice contract
/// (<c>IWaitSlices</c>), whose slices the door drives, or inside another mark. An interface member and its
/// implementations, and an abstract member and its overrides, each carry the mark, or inherit it from the member they
/// implement or override.
/// <para>
/// The type is <c>internal</c> and linked into every project as source (see <c>Directory.Build.props</c>): the analyzer
/// matches it by name.
/// </para>
/// </summary>
[AttributeUsage(validOn: AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
internal sealed class WaitBindingAttribute : Attribute;
