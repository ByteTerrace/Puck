namespace Puck.Abstractions.Text;

/// <summary>The text budget shared by toast validation and overlay leases.</summary>
public static class ToastBadgeCapacity {
    /// <summary>The maximum length of an authored toast badge in UTF-16 code units.</summary>
    public const int Characters = 16;
}
