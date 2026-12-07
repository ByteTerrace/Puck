namespace Puck.SdfVm;

public sealed partial class SdfMeshBakeClosure {
    private static readonly IReadOnlyDictionary<string, string> DemandMeasureMembers = """
Puck.Abstractions!Puck.Abstractions.Cameras.CameraSnapshot.FrustumSlack`0(System.Numerics.Vector3,System.Numerics.Vector3,System.Numerics.Vector3,System.Numerics.Vector3,Single,Single)Single instance
Puck.Abstractions!Puck.Abstractions.Cameras.CameraSnapshot.MaySee`0(System.Numerics.Vector3,System.Numerics.Vector3,System.Numerics.Vector3,System.Numerics.Vector3,Single,Single,Single)Boolean instance
Puck.Abstractions!Puck.Abstractions.Cameras.CameraSnapshot/GrownBox [layout]
Puck.Abstractions!Puck.Abstractions.Cameras.CameraSnapshot/GrownBox..ctor`0(System.Numerics.Vector3,System.Numerics.Vector3,System.Numerics.Vector3,System.Numerics.Vector3,Single)Void instance
Puck.Abstractions!Puck.Abstractions.Cameras.CameraSnapshot/GrownBox.Nearest`0(System.Numerics.Vector3,Single)Single instance
Puck.Abstractions!Puck.Abstractions.Cameras.CameraSnapshot/GrownBox.get_Center`0()System.Numerics.Vector3 instance
Puck.Abstractions!Puck.Abstractions.Cameras.CameraSnapshot/GrownBox.get_HalfX`0()System.Numerics.Vector3 instance
Puck.Abstractions!Puck.Abstractions.Cameras.CameraSnapshot/GrownBox.get_HalfY`0()System.Numerics.Vector3 instance
Puck.Abstractions!Puck.Abstractions.Cameras.CameraSnapshot/GrownBox.get_HalfZ`0()System.Numerics.Vector3 instance
Puck.Abstractions!Puck.Abstractions.Cameras.CameraSnapshot/GrownBox.get_Reach`0()Single instance
Puck.SdfVm!<PrivateImplementationDetails>.InlineArrayElementRefReadOnly`2(!!0&,Int32)!!1&
Puck.SdfVm!<PrivateImplementationDetails>.InlineArrayFirstElementRefReadOnly`2(!!0&)!!1&
Puck.SdfVm!<PrivateImplementationDetails>.InlineArrayFirstElementRef`2(!!0&)!!1&
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand.BoundsOfRead`0(Puck.SdfVm.SdfMeshDemand/BoxRead,Single,Single)Puck.SdfVm.SdfMeshDemand/Bounds instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand.BoundsOf`0(System.Numerics.Vector3,System.Numerics.Vector3,Single,Single)Puck.SdfVm.SdfMeshDemand/Bounds instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand.JoinAnswer`0(Single,Single)Single
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand.TakeChanges`0(Boolean&)System.Collections.Generic.IReadOnlyList`1<Puck.SdfVm.SdfMeshDemand/Change> instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Bounds [layout]
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Bounds..cctor`0()Void
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Bounds..ctor`0(Single,Single,Single,Boolean)Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Bounds.Join`0(Puck.SdfVm.SdfMeshDemand/Bounds)Puck.SdfVm.SdfMeshDemand/Bounds instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Bounds.get_Beyond`0()Single instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Bounds.get_Clearance`0()Single instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Bounds.get_Focal`0()Single instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Bounds.get_None`0()Puck.SdfVm.SdfMeshDemand/Bounds
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Change.get_After`0()Puck.SdfVm.SdfMeshDemand/Viewpoint instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Change.get_Before`0()Puck.SdfVm.SdfMeshDemand/Viewpoint instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Change.get_HadBefore`0()Boolean instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Change.get_HasAfter`0()Boolean instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Change.get_Point`0()Int32 instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Viewpoint.ReachAt`0(System.Numerics.Vector3,System.Numerics.Vector3)Single instance
Puck.SdfVm!Puck.SdfVm.SdfMeshDemand/Viewpoint.Refuses`0(System.Numerics.Vector3,System.Numerics.Vector3,Single&)Boolean instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.<MeasureDemands>g__MeasureCopy|MeasureDemands_0`0(Int32,Puck.SdfVm.SdfMeshPathBake/<>c__DisplayClassMeasureDemands_0&)Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.<MeasureDemands>g__MeasureOwners|MeasureDemands_1`0(Boolean,Int32,Puck.SdfVm.SdfMeshPathBake/<>c__DisplayClassMeasureDemands_0&)Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.<MeasureDemands>g__Measure|MeasureDemands_7`0(Puck.SdfVm.SdfMeshPathBake/Group,Puck.SdfVm.SdfMeshPathBake/<>c__DisplayClassMeasureDemands_0&)Boolean instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.<MeasureDemands>g__Moved|MeasureDemands_5`0(Puck.SdfVm.SdfMeshPathBake/Group,Puck.SdfVm.SdfMeshPathBake/<>c__DisplayClassMeasureDemands_0&)Boolean instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.<MeasureDemands>g__Reaches|MeasureDemands_2`0(Puck.SdfVm.SdfMeshPathBake/Group,Puck.SdfVm.SdfMeshPathBake/<>c__DisplayClassMeasureDemands_0&)Puck.SdfVm.SdfMeshPathBake/ChangeReach instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.ClearQueue`0(Int32)Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.Clocks`0()Puck.SdfVm.SdfMeshPathBake/DemandReadings instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.CoarsestEdgeOf`0(Int32,Puck.SdfVm.SdfMeshPathBake/Group)Single instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.DemandSlack`0(Int32,Puck.SdfVm.SdfMeshPathBake/Group,Single)Single instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.KeepReading`0(Puck.SdfVm.SdfMeshPathBake/Group,Int32,Puck.SdfVm.SdfMeshPathBake/DemandReadings&,Int64)Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.MeasureChosen`0(Int32&,Int64&,Int32,Puck.SdfVm.SdfMeshPathBake/DemandReadings&,Int64)Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.MeasureDemands`0()Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.Queue`0(Int32,Puck.SdfVm.SdfMeshPathBake/Group)Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.ReachOf`0(Puck.SdfVm.SdfMeshPathBake/Group,Puck.SdfVm.SdfMeshDemand/Viewpoint&)Single instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.ReadChosen`0(Int32)Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.Rebias`0(Int32)Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake.Schedule`0(Puck.SdfVm.SdfMeshPathBake/Group,Puck.SdfVm.SdfMeshPathBake/DemandReadings&)Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake/<>c__DisplayClassMeasureDemands_0 [layout]
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake/CopyPose.get_FrameSlot`0()Int32 instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake/DemandEpochs [layout]
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake/DemandReadings [layout]
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake/GroupList.TakeFresh`0()System.Collections.Generic.List`1<Puck.SdfVm.SdfMeshPathBake/Group> instance
Puck.SdfVm!Puck.SdfVm.SdfMeshPathBake/MarkedGroups.Shift`0(Int32)Void instance
Puck.SdfVm!Puck.SdfVm.SdfMeshTier.CoarsestEdge`0(Int32,Int32,Int32)Single
Puck.SdfVm!Puck.SdfVm.SdfMeshTier.DemandedCoarsestEdge`0(Int32,Int32,Int32,Int32)Single
Puck.SdfVm!Puck.SdfVm.SdfMeshTier.DemandedSlack`0(Single,Int32,Int32,Int32,Int32)Single
Puck.SdfVm!Puck.SdfVm.SdfMeshTier.Slack`0(Single,Int32,Int32,Int32)Single
""".Split('\n').ToDictionary(member => member, _ => "Demand measurement selects and prioritizes tiers. The tier is already in the geometry key.", StringComparer.Ordinal);
}
