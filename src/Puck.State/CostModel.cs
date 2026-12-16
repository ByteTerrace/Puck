using Puck.Maths;

namespace Puck.State;

/// <summary>Identity and service policy for the portable semantic cost model, whose reference-cycle prices are not
/// calibrated: rule work is priced in time by <c>RuleCostCalibration</c> (the <c>bench calibrate rules</c> run) instead.</summary>
public sealed class CostModel {
    /// <summary>Gets the uncalibrated portable model. No host discovery participates in its identity.</summary>
    public static CostModel Default { get; } = new(
        id: "puck.cost.portable-model.v1",
        referenceProfile: CostModelProfile.Portable
    );
    /// <summary>Gets the model identifier.</summary>
    public string Id { get; }
    /// <summary>Gets the abstract service policy.</summary>
    public CostModelProfile ReferenceProfile { get; }

    private CostModel(string id, CostModelProfile referenceProfile) {
        Id = id;
        ReferenceProfile = referenceProfile;
    }
}
