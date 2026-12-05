namespace Puck.SdfVm;

public sealed partial class SdfWorldResidency {
    private readonly List<SdfShadeSubmission> m_shadeSubmissions = [];
    private string[] m_lostShadeIdentities = [];

    /// <summary>Gets the shading identities of every submission recorded on this residency whose completion has not been
    /// proven (<see cref="SdfShadeSlots"/>), in ordinal order without duplicates. A submission a device loss interrupted
    /// stays here: neither a lost nor an abandoned submission is ever read as completed.</summary>
    public IReadOnlyList<string> InFlightShadeIdentities => m_shadeSubmissions.SelectMany(static s => s.Identities)
        .Concat(m_lostShadeIdentities).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    internal void SubmittedShade(SdfShadeSubmission submission) => m_shadeSubmissions.Add(item: submission);
    internal void RetireShade(SdfShadeSubmission submission) => _ = m_shadeSubmissions.Remove(item: submission);
    // Keep the identities of the lost device generation for quarantine, without retaining its submissions.
    private void LoseShade() {
        if (m_shadeSubmissions.Count == 0) { return; }
        m_lostShadeIdentities = m_shadeSubmissions.SelectMany(static s => s.Identities).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var submission in m_shadeSubmissions) { submission.Lose(); }
        m_shadeSubmissions.Clear();
    }
}
