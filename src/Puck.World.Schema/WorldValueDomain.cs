using System.Collections.Frozen;
using System.Text.Json;
using Puck.Abstractions.Cameras;
using Puck.SignedDistance;
using Puck.World.Authoring;

namespace Puck.World;

/// <summary>One bindable presentation scalar of the document model and the one domain it declares: the
/// <see cref="BindableScalar"/> or <see cref="BindableAngle"/> member <paramref name="Member"/> of
/// <paramref name="Owner"/>.</summary>
/// <param name="Owner">The model type that declares the member.</param>
/// <param name="Member">The member's CLR name.</param>
/// <param name="Domain">The numbers the field admits.</param>
/// <param name="Why">What a value outside the domain would break, which a refusal states, or <see langword="null"/>
/// when the domain speaks for itself.</param>
public sealed record WorldValueField(Type Owner, string Member, WorldValueDomain Domain, string? Why = null) {
    /// <summary>Gets the member's document name, the last segment of every path that names the field.</summary>
    public string Name { get; } = JsonNamingPolicy.CamelCase.ConvertName(name: Member);
}
/// <summary>
/// The declaration of every bindable presentation scalar's domain, one row per <see cref="BindableScalar"/> and
/// <see cref="BindableAngle"/> member of the document model. The validator judges a field's literal, keys and bound
/// starting value against its row, and the presentation maps the field's resolved value through the same row's domain
/// (<see cref="WorldValueDomain.Map"/>), so the two never disagree. A member whose every finite number is admissible declares <see cref="WorldValueDomain.Finite"/>.
/// A plain-number member whose domain a kernel depends on (<see cref="VolumeSoftness"/>) has a row too, judged where
/// its document is validated.
/// </summary>
public static class WorldValueFields {
    /// <summary>Glass shadow extinction, refused at the creation palette door.</summary>
    public static WorldValueField GlassShadowDensity { get; } = new(typeof(PaletteGlassDocument), nameof(PaletteGlassDocument.ShadowDensity), WorldValueDomain.NonNegative);
    /// <summary>The share of a glass's colour the light it passes carries, refused at the creation palette door.</summary>
    public static WorldValueField GlassCastsColor { get; } = new(typeof(PaletteGlassDocument), nameof(PaletteGlassDocument.CastsColor), WorldValueDomain.NonNegative);
    /// <summary>A speaker feed's gain, sharing the audio gain ceiling.</summary>
    public static WorldValueField SpeakerGain { get; } = new(typeof(WorldSpeakerFeed), nameof(WorldSpeakerFeed.Gain), new WorldValueDomain(
        Maximum: CreationSoundDocument.MaxLevel,
        Minimum: 0f
    ));

    /// <summary>The brightest illuminance a directional light admits, in lux: twice the brightest sunlight at the Earth's
    /// surface, so a weight authored as if it were lux, or lux authored as a weight, is caught by name.</summary>
    public const float MaxIlluminance = 250000f;
    /// <summary>The brightest luminous intensity a point or spot light admits, in candela: a stadium floodlight's.</summary>
    public const float MaxIntensity = 10000000f;
    /// <summary>The largest luminous power a point or spot light admits, in lumens.</summary>
    public const float MaxPower = 100000000f;
    /// <summary>The brightest luminance a sky layer, a rim, a fog or a medium admits, in nits: the sun's own disc.</summary>
    public const float MaxLuminance = 2000000000f;

    // The photometric domains the lights and the sky share.
    private static readonly WorldValueDomain Temperature = new(Maximum: SdfPhotometry.MaximumTemperature, Minimum: SdfPhotometry.MinimumTemperature);
    private static readonly WorldValueDomain Intensity = new(Maximum: MaxIntensity, Minimum: 0f);
    private static readonly WorldValueDomain Power = new(Maximum: MaxPower, Minimum: 0f);
    private static readonly WorldValueDomain Luminance = new(Maximum: MaxLuminance, Minimum: 0f);

    private const string IntensityWhy = "a luminous intensity in candela";
    private const string LuminanceWhy = "a luminance in nits";
    private const string PowerWhy = "a luminous power in lumens";
    private const string TemperatureWhy = "a colour temperature in kelvin, on the black-body locus between a candle's and a blue sky's";

    /// <summary>A particle emitter's density, in particles per cubic metre.</summary>
    public static WorldValueField ParticleDensity { get; } = new(typeof(WorldRenderParticles), nameof(WorldRenderParticles.Density), WorldValueDomain.NonNegative);
    /// <summary>The luminance, in nits, a particle emits a colour of one at.</summary>
    public static WorldValueField ParticleLuminance { get; } = new(typeof(WorldRenderParticles), nameof(WorldRenderParticles.Luminance), Luminance, Why: LuminanceWhy);
    /// <summary>A world render lane, an anonymous number the world's materials and volumes read.</summary>
    public static WorldValueField RenderLane { get; } = new(typeof(WorldRenderLane), nameof(WorldRenderLane.Value), WorldValueDomain.Finite);
    /// <summary>Explicit diffuse light admitted to indirect transport.</summary>
    public static WorldValueField IndirectLights { get; } = new(typeof(WorldRenderIndirectSources), nameof(WorldRenderIndirectSources.Lights), WorldValueDomain.Unit);
    /// <summary>Material emission admitted to indirect transport.</summary>
    public static WorldValueField IndirectEmission { get; } = new(typeof(WorldRenderIndirectSources), nameof(WorldRenderIndirectSources.Emission), WorldValueDomain.Unit);
    /// <summary>Acquired screen emission admitted to indirect transport.</summary>
    public static WorldValueField IndirectScreens { get; } = new(typeof(WorldRenderIndirectSources), nameof(WorldRenderIndirectSources.Screens), WorldValueDomain.Unit);
    /// <summary>Certified world-exit sky radiance admitted to indirect transport.</summary>
    public static WorldValueField IndirectSky { get; } = new(typeof(WorldRenderIndirectSources), nameof(WorldRenderIndirectSources.Sky), WorldValueDomain.Unit);
    /// <summary>Reflected previous-sweep radiance admitted at each feedback hit.</summary>
    public static WorldValueField IndirectFeedback { get; } = new(typeof(WorldRenderIndirectSources), nameof(WorldRenderIndirectSources.Feedback), WorldValueDomain.Unit);
    /// <summary>Receiver-only indirect diffuse gain.</summary>
    public static WorldValueField IndirectIntensity { get; } = new(typeof(WorldRenderIndirectApply), nameof(WorldRenderIndirectApply.Intensity), WorldValueDomain.Unit);
    /// <summary>Receiver-only ambient-occlusion attenuation.</summary>
    public static WorldValueField IndirectContact { get; } = new(typeof(WorldRenderIndirectApply), nameof(WorldRenderIndirectApply.Contact), WorldValueDomain.Unit);
    /// <summary>A light's indirect diffuse gain.</summary>
    public static WorldValueField LightBounce { get; } = new(typeof(WorldRenderLight), nameof(WorldRenderLight.Bounce), WorldValueDomain.NonNegative);
    /// <summary>A directional light's illuminance, in lux, up to twice the brightest sunlight at the Earth's surface.</summary>
    public static WorldValueField DirectionalIlluminance { get; } = new(typeof(WorldRenderLight.Directional), nameof(WorldRenderLight.Directional.Illuminance), new WorldValueDomain(
        Maximum: MaxIlluminance,
        Minimum: 0f
    ), Why: "an illuminance in lux, which no sun exceeds");
    /// <summary>A directional light's colour temperature, in kelvin.</summary>
    public static WorldValueField DirectionalTemperature { get; } = new(typeof(WorldRenderLight.Directional), nameof(WorldRenderLight.Directional.Temperature), Temperature, Why: TemperatureWhy);
    /// <summary>A point light's luminous intensity, in candela.</summary>
    public static WorldValueField PointIntensity { get; } = new(typeof(WorldRenderLight.Point), nameof(WorldRenderLight.Point.Intensity), Intensity, Why: IntensityWhy);
    /// <summary>A point light's luminous power, in lumens.</summary>
    public static WorldValueField PointPower { get; } = new(typeof(WorldRenderLight.Point), nameof(WorldRenderLight.Point.Power), Power, Why: PowerWhy);
    /// <summary>A point light's colour temperature, in kelvin.</summary>
    public static WorldValueField PointTemperature { get; } = new(typeof(WorldRenderLight.Point), nameof(WorldRenderLight.Point.Temperature), Temperature, Why: TemperatureWhy);
    /// <summary>A tube light's luminous intensity per metre, in candela per metre.</summary>
    public static WorldValueField TubeIntensity { get; } = new(typeof(WorldRenderLight.Tube), nameof(WorldRenderLight.Tube.Intensity), Intensity, Why: IntensityWhy);
    /// <summary>A tube light's luminous power, in lumens.</summary>
    public static WorldValueField TubePower { get; } = new(typeof(WorldRenderLight.Tube), nameof(WorldRenderLight.Tube.Power), Power, Why: PowerWhy);
    /// <summary>A tube light's colour temperature, in kelvin.</summary>
    public static WorldValueField TubeTemperature { get; } = new(typeof(WorldRenderLight.Tube), nameof(WorldRenderLight.Tube.Temperature), Temperature, Why: TemperatureWhy);
    /// <summary>A spot light's luminous intensity along its aim, in candela.</summary>
    public static WorldValueField SpotIntensity { get; } = new(typeof(WorldRenderLight.Spot), nameof(WorldRenderLight.Spot.Intensity), Intensity, Why: IntensityWhy);
    /// <summary>A spot light's luminous power, in lumens.</summary>
    public static WorldValueField SpotPower { get; } = new(typeof(WorldRenderLight.Spot), nameof(WorldRenderLight.Spot.Power), Power, Why: PowerWhy);
    /// <summary>A spot light's colour temperature, in kelvin.</summary>
    public static WorldValueField SpotTemperature { get; } = new(typeof(WorldRenderLight.Spot), nameof(WorldRenderLight.Spot.Temperature), Temperature, Why: TemperatureWhy);
    /// <summary>A spot light's outer half angle, in radians, above zero and up to a quarter turn.</summary>
    public static WorldValueField SpotAngle { get; } = new(typeof(WorldRenderLight.Spot), nameof(WorldRenderLight.Spot.Angle), new WorldValueDomain(
        Maximum: (MathF.PI / 2f),
        Minimum: 0f,
        MinimumOpen: true
    ), Why: "a cone wider than a hemisphere is a point light");
    /// <summary>A spot light's inner half angle, in radians, up to a quarter turn.</summary>
    public static WorldValueField SpotInnerAngle { get; } = new(typeof(WorldRenderLight.Spot), nameof(WorldRenderLight.Spot.InnerAngle), new WorldValueDomain(
        Maximum: (MathF.PI / 2f),
        Minimum: 0f
    ));
    /// <summary>A sky layer's luminance, in nits.</summary>
    public static WorldValueField SkyLayerLuminance { get; } = new(typeof(WorldRenderSkyLayer), nameof(WorldRenderSkyLayer.Luminance), Luminance, Why: LuminanceWhy);
    /// <summary>The fog's luminance, in nits.</summary>
    public static WorldValueField FogLuminance { get; } = new(typeof(WorldRenderFog), nameof(WorldRenderFog.Luminance), Luminance, Why: LuminanceWhy);
    /// <summary>The medium's luminance, in nits.</summary>
    public static WorldValueField MediumLuminance { get; } = new(typeof(WorldRenderMedium), nameof(WorldRenderMedium.Luminance), Luminance, Why: LuminanceWhy);
    /// <summary>A directional light's angular radius, in radians, from zero (a point source) up to the widest penumbra the
    /// lights table carries.</summary>
    public static WorldValueField DirectionalAngularRadius { get; } = new(typeof(WorldRenderLight.Directional), nameof(WorldRenderLight.Directional.AngularRadius), new WorldValueDomain(
        Maximum: MathF.Atan(x: SdfLights.MaxPenumbraSlope),
        Minimum: 0f
    ));
    /// <summary>The sky's ambient gain.</summary>
    public static WorldValueField EnvironmentAmbient { get; } = new(typeof(WorldRenderEnvironment), nameof(WorldRenderEnvironment.Ambient), WorldValueDomain.NonNegative);
    /// <summary>The camera exposure's hold, in <c>EV100</c>: zero releases it.</summary>
    public static WorldValueField ExposureHold { get; } = new(typeof(WorldRenderExposure), nameof(WorldRenderExposure.Hold), new WorldValueDomain(
        Maximum: SdfPhotometry.MaximumEv100,
        Minimum: 0f
    ));
    /// <summary>The camera exposure's manual or starting value, in <c>EV100</c>.</summary>
    public static WorldValueField ExposureEv100 { get; } = new(typeof(WorldRenderExposure), nameof(WorldRenderExposure.Ev100), new WorldValueDomain(
        Maximum: SdfPhotometry.MaximumEv100,
        Minimum: SdfPhotometry.MinimumEv100
    ));
    /// <summary>The automatic exposure's floor, in <c>EV100</c>: the darkest scene it brightens.</summary>
    public static WorldValueField ExposureMinimum { get; } = new(typeof(WorldRenderExposure), nameof(WorldRenderExposure.Minimum), new WorldValueDomain(
        Maximum: SdfPhotometry.MaximumEv100,
        Minimum: SdfPhotometry.MinimumEv100
    ));
    /// <summary>The automatic exposure's ceiling, in <c>EV100</c>.</summary>
    public static WorldValueField ExposureMaximum { get; } = new(typeof(WorldRenderExposure), nameof(WorldRenderExposure.Maximum), new WorldValueDomain(
        Maximum: SdfPhotometry.MaximumEv100,
        Minimum: SdfPhotometry.MinimumEv100
    ));
    /// <summary>The automatic exposure's compensation, in stops.</summary>
    public static WorldValueField ExposureCompensation { get; } = new(typeof(WorldRenderExposure), nameof(WorldRenderExposure.Compensation), new WorldValueDomain(
        Maximum: WorldRenderExposure.MaxCompensation,
        Minimum: WorldRenderExposure.MinCompensation
    ));
    /// <summary>The automatic exposure meter's dark percentile: the share of the darkest pixels it leaves out.</summary>
    public static WorldValueField ExposureLow { get; } = new(typeof(WorldRenderExposure), nameof(WorldRenderExposure.Low), WorldValueDomain.Unit);
    /// <summary>The sky's reflection gain.</summary>
    public static WorldValueField EnvironmentReflection { get; } = new(typeof(WorldRenderEnvironment), nameof(WorldRenderEnvironment.Reflection), WorldValueDomain.NonNegative);
    /// <summary>A sky panel's intensity.</summary>
    public static WorldValueField PanelIntensity { get; } = new(typeof(WorldRenderSkyLayer.Panel), nameof(WorldRenderSkyLayer.Panel.Intensity), WorldValueDomain.NonNegative);
    /// <summary>A sky panel's blur.</summary>
    public static WorldValueField PanelBlur { get; } = new(typeof(WorldRenderSkyLayer.Panel), nameof(WorldRenderSkyLayer.Panel.Blur), WorldValueDomain.NonNegative);
    /// <summary>A rim light's luminance, in nits.</summary>
    public static WorldValueField RimLuminance { get; } = new(typeof(WorldRenderLight.Rim), nameof(WorldRenderLight.Rim.Luminance), Luminance, Why: LuminanceWhy);
    /// <summary>A rim light's power.</summary>
    public static WorldValueField RimPower { get; } = new(typeof(WorldRenderLight.Rim), nameof(WorldRenderLight.Rim.Power), WorldValueDomain.NonNegative);
    /// <summary>An occluder's radius.</summary>
    public static WorldValueField OccluderRadius { get; } = new(typeof(WorldRenderLight.Occluder), nameof(WorldRenderLight.Occluder.Radius), WorldValueDomain.Positive);
    /// <summary>An occluder's weight.</summary>
    public static WorldValueField OccluderWeight { get; } = new(typeof(WorldRenderLight.Occluder), nameof(WorldRenderLight.Occluder.Weight), WorldValueDomain.Unit);
    /// <summary>The curvature cavity gain.</summary>
    public static WorldValueField CurvatureCavity { get; } = new(typeof(WorldRenderCurvature), nameof(WorldRenderCurvature.Cavity), WorldValueDomain.NonNegative);
    /// <summary>The curvature rim gain.</summary>
    public static WorldValueField CurvatureRim { get; } = new(typeof(WorldRenderCurvature), nameof(WorldRenderCurvature.Rim), WorldValueDomain.NonNegative);
    /// <summary>The curvature ink gain.</summary>
    public static WorldValueField CurvatureInk { get; } = new(typeof(WorldRenderCurvature), nameof(WorldRenderCurvature.Ink), WorldValueDomain.NonNegative);
    /// <summary>The ink band's lower end.</summary>
    public static WorldValueField CurvatureInkLow { get; } = new(typeof(WorldRenderCurvature), nameof(WorldRenderCurvature.InkLow), WorldValueDomain.NonNegative);
    /// <summary>The ink band's upper end.</summary>
    public static WorldValueField CurvatureInkHigh { get; } = new(typeof(WorldRenderCurvature), nameof(WorldRenderCurvature.InkHigh), WorldValueDomain.NonNegative);
    /// <summary>A gradient stop's elevation, the sine of its angle above the horizon.</summary>
    public static WorldValueField StopElevation { get; } = new(typeof(WorldRenderSkyStop), nameof(WorldRenderSkyStop.Elevation), new WorldValueDomain(
        Maximum: 1f,
        Minimum: -1f
    ));
    /// <summary>The sun disc's angular radius, in radians, above zero and up to a quarter turn.</summary>
    public static WorldValueField DiscRadius { get; } = new(typeof(WorldRenderSkyLayer.Disc), nameof(WorldRenderSkyLayer.Disc.Radius), new WorldValueDomain(
        Maximum: (MathF.PI / 2f),
        Minimum: 0f,
        MinimumOpen: true
    ));
    /// <summary>The sun disc's intensity.</summary>
    public static WorldValueField DiscIntensity { get; } = new(typeof(WorldRenderSkyLayer.Disc), nameof(WorldRenderSkyLayer.Disc.Intensity), WorldValueDomain.NonNegative);
    /// <summary>The stars' brightness.</summary>
    public static WorldValueField StarBrightness { get; } = new(typeof(WorldRenderSkyLayer.Stars), nameof(WorldRenderSkyLayer.Stars.Brightness), WorldValueDomain.NonNegative);
    /// <summary>The share of stars that twinkle.</summary>
    public static WorldValueField TwinkleShare { get; } = new(typeof(WorldRenderSkyTwinkle), nameof(WorldRenderSkyTwinkle.Share), WorldValueDomain.Unit);
    /// <summary>How deep a twinkle dims a star.</summary>
    public static WorldValueField TwinkleDepth { get; } = new(typeof(WorldRenderSkyTwinkle), nameof(WorldRenderSkyTwinkle.Depth), WorldValueDomain.Unit);
    /// <summary>The twinkle's rate, in cycles per second.</summary>
    public static WorldValueField TwinkleRate { get; } = new(typeof(WorldRenderSkyTwinkle), nameof(WorldRenderSkyTwinkle.Rate), WorldValueDomain.Positive);
    /// <summary>The clouds' coverage.</summary>
    public static WorldValueField CloudCoverage { get; } = new(typeof(WorldRenderSkyLayer.Clouds), nameof(WorldRenderSkyLayer.Clouds.Coverage), WorldValueDomain.Unit);
    /// <summary>The clouds' softness, the width of the band a cloud's edge fades across.</summary>
    public static WorldValueField CloudSoftness { get; } = new(typeof(WorldRenderSkyLayer.Clouds), nameof(WorldRenderSkyLayer.Clouds.Softness), new WorldValueDomain(
        Maximum: 1f,
        Minimum: SdfSky.MinCloudSoftness
    ), Why: "a narrower band leaves the cloud edge's smoothstep without two distinct edges");
    /// <summary>The clouds' scale.</summary>
    public static WorldValueField CloudScale { get; } = new(typeof(WorldRenderSkyLayer.Clouds), nameof(WorldRenderSkyLayer.Clouds.Scale), WorldValueDomain.Positive);
    /// <summary>The clouds' spin rate, in radians per second.</summary>
    public static WorldValueField CloudSpin { get; } = new(typeof(WorldRenderSkyLayer.Clouds), nameof(WorldRenderSkyLayer.Clouds.Spin), WorldValueDomain.Finite);
    /// <summary>The clouds' curl, in radians.</summary>
    public static WorldValueField CloudCurl { get; } = new(typeof(WorldRenderSkyLayer.Clouds), nameof(WorldRenderSkyLayer.Clouds.Curl), WorldValueDomain.Finite);
    /// <summary>The fog's density per world unit.</summary>
    public static WorldValueField FogDensity { get; } = new(typeof(WorldRenderFog), nameof(WorldRenderFog.Density), WorldValueDomain.NonNegative);
    /// <summary>An air kind's base height.</summary>
    public static WorldValueField AirBase { get; } = new(typeof(WorldRenderAirHeight), nameof(WorldRenderAirHeight.Base), WorldValueDomain.Finite);
    /// <summary>An air kind's falloff rise, at or above the thinnest layer a height profile admits.</summary>
    public static WorldValueField AirFalloff { get; } = new(typeof(WorldRenderAirHeight), nameof(WorldRenderAirHeight.Falloff), new WorldValueDomain(
        Maximum: float.PositiveInfinity,
        Minimum: SdfAtmosphere.MinFalloff
    ), Why: "a thinner layer is a level boundary, which the medium's surface spells");
    /// <summary>The share of the light the haze takes over the far distance.</summary>
    public static WorldValueField HazeAmount { get; } = new(typeof(WorldRenderHaze), nameof(WorldRenderHaze.Amount), new WorldValueDomain(
        Maximum: SdfAtmosphere.MaxHazeAmount,
        Minimum: 0f
    ), Why: "a haze that takes all the light has no finite extinction");
    /// <summary>The fog's Henyey-Greenstein anisotropy toward the bodies' light.</summary>
    public static WorldValueField FogAnisotropy { get; } = new(typeof(WorldRenderFog), nameof(WorldRenderFog.Anisotropy), new WorldValueDomain(
        Maximum: SdfAtmosphere.MaxFogAnisotropy,
        Minimum: 0f
    ), Why: "a sharper forward lobe collapses toward a point the composite cannot sample");
    /// <summary>The haze's Henyey-Greenstein anisotropy.</summary>
    public static WorldValueField HazeAnisotropy { get; } = new(typeof(WorldRenderHaze), nameof(WorldRenderHaze.Anisotropy), new WorldValueDomain(
        Maximum: SdfAtmosphere.MaxHazeAnisotropy,
        Minimum: 0f
    ), Why: "a sharper forward lobe collapses toward a point the composite cannot sample");
    /// <summary>The medium's surface height.</summary>
    public static WorldValueField MediumSurface { get; } = new(typeof(WorldRenderMedium), nameof(WorldRenderMedium.Surface), WorldValueDomain.Finite);
    /// <summary>The medium's extinction per world unit.</summary>
    public static WorldValueField MediumExtinction { get; } = new(typeof(WorldRenderMedium), nameof(WorldRenderMedium.Extinction), WorldValueDomain.NonNegative);
    /// <summary>A sky layer's opacity.</summary>
    public static WorldValueField SkyLayerOpacity { get; } = new(typeof(WorldRenderSkyLayer), nameof(WorldRenderSkyLayer.Opacity), WorldValueDomain.Unit);
    /// <summary>A sky layer's turn about the sky frame's up, in radians.</summary>
    public static WorldValueField SkyLayerTurn { get; } = new(typeof(WorldRenderSkyTransform), nameof(WorldRenderSkyTransform.Turn), WorldValueDomain.Finite);
    /// <summary>A sky layer's tilt about the sky frame's right axis, in radians.</summary>
    public static WorldValueField SkyLayerTilt { get; } = new(typeof(WorldRenderSkyTransform), nameof(WorldRenderSkyTransform.Tilt), WorldValueDomain.Finite);
    /// <summary>An aurora's brightness.</summary>
    public static WorldValueField AuroraIntensity { get; } = new(typeof(WorldRenderSkyLayer.Aurora), nameof(WorldRenderSkyLayer.Aurora.Intensity), WorldValueDomain.NonNegative);
    /// <summary>An aurora's base elevation, in radians, from the nadir to the zenith.</summary>
    public static WorldValueField AuroraBase { get; } = new(typeof(WorldRenderSkyLayer.Aurora), nameof(WorldRenderSkyLayer.Aurora.Base), new WorldValueDomain(
        Maximum: (MathF.PI / 2f),
        Minimum: -(MathF.PI / 2f)
    ));
    /// <summary>An aurora's height above its base, in radians, above zero and up to a half turn.</summary>
    public static WorldValueField AuroraHeight { get; } = new(typeof(WorldRenderSkyLayer.Aurora), nameof(WorldRenderSkyLayer.Aurora.Height), new WorldValueDomain(
        Maximum: MathF.PI,
        Minimum: 0f,
        MinimumOpen: true
    ), Why: "the kernel divides by a curtain's height");
    /// <summary>How far an aurora's base wavers, in radians.</summary>
    public static WorldValueField AuroraFold { get; } = new(typeof(WorldRenderSkyLayer.Aurora), nameof(WorldRenderSkyLayer.Aurora.Fold), WorldValueDomain.NonNegative);
    /// <summary>A noise layer's coverage.</summary>
    public static WorldValueField NoiseCoverage { get; } = new(typeof(WorldRenderSkyLayer.Noise), nameof(WorldRenderSkyLayer.Noise.Coverage), WorldValueDomain.Unit);
    /// <summary>A panorama's brightness.</summary>
    public static WorldValueField PanoramaIntensity { get; } = new(typeof(WorldRenderSkyLayer.Panorama), nameof(WorldRenderSkyLayer.Panorama.Intensity), WorldValueDomain.NonNegative);
    /// <summary>A scrim's alpha.</summary>
    public static WorldValueField ScrimAlpha { get; } = new(typeof(WorldThemeScrim), nameof(WorldThemeScrim.Alpha), WorldValueDomain.Unit);
    /// <summary>The glow's ring alpha.</summary>
    public static WorldValueField GlowRingAlpha { get; } = new(typeof(WorldThemeGlowStyle), nameof(WorldThemeGlowStyle.RingAlpha), WorldValueDomain.Unit);
    /// <summary>The glow's halo alpha.</summary>
    public static WorldValueField GlowHaloAlpha { get; } = new(typeof(WorldThemeGlowStyle), nameof(WorldThemeGlowStyle.HaloAlpha), WorldValueDomain.Unit);
    /// <summary>The neutral glow's ring alpha.</summary>
    public static WorldValueField GlowNeutralRingAlpha { get; } = new(typeof(WorldThemeGlowStyle), nameof(WorldThemeGlowStyle.NeutralRingAlpha), WorldValueDomain.Unit);
    /// <summary>The neutral glow's halo alpha.</summary>
    public static WorldValueField GlowNeutralHaloAlpha { get; } = new(typeof(WorldThemeGlowStyle), nameof(WorldThemeGlowStyle.NeutralHaloAlpha), WorldValueDomain.Unit);
    /// <summary>A marker chip's alpha.</summary>
    public static WorldValueField MarkerChipAlpha { get; } = new(typeof(WorldMarkerStyle), nameof(WorldMarkerStyle.ChipAlpha), WorldValueDomain.Unit);
    /// <summary>A marker ring's alpha.</summary>
    public static WorldValueField MarkerRingAlpha { get; } = new(typeof(WorldMarkerStyle), nameof(WorldMarkerStyle.RingAlpha), WorldValueDomain.Unit);
    /// <summary>A cloud volume's softness, a literal a creation authors.</summary>
    public static WorldValueField VolumeSoftness { get; } = new(typeof(VolumeDocument), nameof(VolumeDocument.Softness), VolumeDocument.SoftnessDomain);
    /// <summary>An orbit's yaw, in radians.</summary>
    public static WorldValueField OrbitYaw { get; } = new(typeof(WorldCameraProgramOp.Orbit), nameof(WorldCameraProgramOp.Orbit.Yaw), WorldValueDomain.Finite);
    /// <summary>An orbit's pitch, in radians.</summary>
    public static WorldValueField OrbitPitch { get; } = new(typeof(WorldCameraProgramOp.Orbit), nameof(WorldCameraProgramOp.Orbit.Pitch), WorldValueDomain.Finite);
    /// <summary>A first-person op's authored view request.</summary>
    public static WorldValueField FirstPersonActive { get; } = new(typeof(WorldCameraProgramOp.FirstPerson), nameof(WorldCameraProgramOp.FirstPerson.Active), WorldValueDomain.Unit);
    /// <summary>A clearance op's cutaway: zero keeps the room, one keeps the body solid and cuts walls away.</summary>
    public static WorldValueField ClearanceCutaway { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.Cutaway), WorldValueDomain.Unit);
    /// <summary>A clearance op's eye radius, in full-size metres.</summary>
    public static WorldValueField ClearanceEyeRadius { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.EyeRadius), WorldValueDomain.Positive);
    /// <summary>A clearance op's surface skin, in full-size metres.</summary>
    public static WorldValueField ClearanceSurfaceSkin { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.SurfaceSkin), WorldValueDomain.Positive);
    /// <summary>A clearance op's rise ceiling above the rig's elevation, in radians.</summary>
    public static WorldValueField ClearanceMaxRise { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.MaxRise), new WorldValueDomain(
        Maximum: (MathF.PI / 2f),
        Minimum: 0f
    ), Why: "a rise past a quarter turn looks back over the top of the subject");
    /// <summary>A clearance op's preferred shortest boom, in full-size metres.</summary>
    public static WorldValueField ClearanceMinimumBoom { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.MinimumBoom), WorldValueDomain.NonNegative);
    /// <summary>A clearance op's boom length where the body starts to fade, in full-size metres.</summary>
    public static WorldValueField ClearanceFadeStart { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.FadeStart), WorldValueDomain.NonNegative);
    /// <summary>A clearance op's boom length where the body is hidden, in full-size metres.</summary>
    public static WorldValueField ClearanceFadeEnd { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.FadeEnd), WorldValueDomain.NonNegative);
    /// <summary>A clearance op's boom fraction where the target starts to migrate.</summary>
    public static WorldValueField ClearanceCloseTargetStart { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.CloseTargetStartFraction), WorldValueDomain.Unit);
    /// <summary>A clearance op's boom fraction where the target reaches its close target.</summary>
    public static WorldValueField ClearanceCloseTargetFull { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.CloseTargetFullFraction), WorldValueDomain.Unit);
    /// <summary>A clearance op's near-plane margin short of the body, in full-size metres.</summary>
    public static WorldValueField ClearanceNearMargin { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.NearMargin), WorldValueDomain.NonNegative);
    /// <summary>A clearance op's retraction skin short of a hit, in full-size metres.</summary>
    public static WorldValueField ClearanceRetractionSkin { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.RetractionSkin), WorldValueDomain.NonNegative);
    /// <summary>A clearance op's sweep start past a shell round an obstructed target, in full-size metres.</summary>
    public static WorldValueField ClearanceObstructedTargetSkin { get; } = new(typeof(WorldCameraProgramOp.Clearance), nameof(WorldCameraProgramOp.Clearance.ObstructedTargetSkin), WorldValueDomain.NonNegative);
    /// <summary>A cut op's surface, counted from the eye; below one cuts nothing.</summary>
    public static WorldValueField CutSurface { get; } = new(typeof(WorldCameraProgramOp.Cut), nameof(WorldCameraProgramOp.Cut.Surface), WorldValueDomain.Finite);
    /// <summary>A cut op's skin past the surface's far side, in metres.</summary>
    public static WorldValueField CutSkin { get; } = new(typeof(WorldCameraProgramOp.Cut), nameof(WorldCameraProgramOp.Cut.Skin), WorldValueDomain.NonNegative);
    /// <summary>A cut op's reach along the centre ray, in metres.</summary>
    public static WorldValueField CutReach { get; } = new(typeof(WorldCameraProgramOp.Cut), nameof(WorldCameraProgramOp.Cut.Reach), WorldValueDomain.Positive);
    /// <summary>A cut op's hold on its focused wall, in metres.</summary>
    public static WorldValueField CutHold { get; } = new(typeof(WorldCameraProgramOp.Cut), nameof(WorldCameraProgramOp.Cut.Hold), WorldValueDomain.NonNegative);
    /// <summary>A cut op's cleared radius about the line of sight at the eye, in metres.</summary>
    public static WorldValueField CutRadius { get; } = new(typeof(WorldCameraProgramOp.Cut), nameof(WorldCameraProgramOp.Cut.Radius), WorldValueDomain.NonNegative);
    /// <summary>A cut op's cleared radius gained a metre along the line of sight.</summary>
    public static WorldValueField CutSpread { get; } = new(typeof(WorldCameraProgramOp.Cut), nameof(WorldCameraProgramOp.Cut.Spread), WorldValueDomain.NonNegative);
    /// <summary>A cut op's lead field of view, in radians, within a camera's.</summary>
    public static WorldValueField CutLeadFieldOfView { get; } = new(typeof(WorldCameraProgramOp.Cut), nameof(WorldCameraProgramOp.Cut.LeadFieldOfView), new WorldValueDomain(
        Maximum: MathF.PI,
        MaximumOpen: true,
        Minimum: CameraSnapshot.MinFieldOfViewRadians
    ), Why: "a camera cannot be built outside it");
    /// <summary>A path op's fraction along its curve.</summary>
    public static WorldValueField PathFraction { get; } = new(typeof(WorldCameraProgramOp.Path), nameof(WorldCameraProgramOp.Path.Fraction), WorldValueDomain.Finite);
    /// <summary>A field-of-view op's angle, in radians, from the narrowest a camera is built with to just under a half
    /// turn.</summary>
    public static WorldValueField FieldOfView { get; } = new(typeof(WorldCameraProgramOp.FieldOfView), nameof(WorldCameraProgramOp.FieldOfView.FieldOfViewRadians), new WorldValueDomain(
        Maximum: MathF.PI,
        MaximumOpen: true,
        Minimum: CameraSnapshot.MinFieldOfViewRadians
    ), Why: "a camera cannot be built outside it");
    /// <summary>A blend op's weight: zero resolves its first program, one its second.</summary>
    public static WorldValueField BlendWeight { get; } = new(typeof(WorldCameraProgramOp.Blend), nameof(WorldCameraProgramOp.Blend.Weight), WorldValueDomain.Unit);
    /// <summary>A select op's key.</summary>
    public static WorldValueField SelectKey { get; } = new(typeof(WorldCameraProgramOp.SelectProgram), nameof(WorldCameraProgramOp.SelectProgram.Key), WorldValueDomain.Finite);
    /// <summary>A bound camera subject's x axis, in metres.</summary>
    public static WorldValueField BoundPointX { get; } = new(typeof(WorldCameraSubject.BoundPoint), nameof(WorldCameraSubject.BoundPoint.X), WorldValueDomain.Finite);
    /// <summary>A bound camera subject's y axis, in metres.</summary>
    public static WorldValueField BoundPointY { get; } = new(typeof(WorldCameraSubject.BoundPoint), nameof(WorldCameraSubject.BoundPoint.Y), WorldValueDomain.Finite);
    /// <summary>A bound camera subject's z axis, in metres.</summary>
    public static WorldValueField BoundPointZ { get; } = new(typeof(WorldCameraSubject.BoundPoint), nameof(WorldCameraSubject.BoundPoint.Z), WorldValueDomain.Finite);
    /// <summary>A seat framing row's condition.</summary>
    public static WorldValueField SeatFramingWhen { get; } = new(typeof(WorldSeatFraming), nameof(WorldSeatFraming.When), WorldValueDomain.Finite);
    /// <summary>A haptic row's low-frequency motor intensity.</summary>
    public static WorldValueField HapticLow { get; } = new(typeof(WorldHapticRow), nameof(WorldHapticRow.Low), WorldValueDomain.Unit);
    /// <summary>A haptic row's high-frequency motor intensity.</summary>
    public static WorldValueField HapticHigh { get; } = new(typeof(WorldHapticRow), nameof(WorldHapticRow.High), WorldValueDomain.Unit);
    /// <summary>A haptic row's state-driven trigger scalar.</summary>
    public static WorldValueField HapticSignal { get; } = new(typeof(WorldHapticRow), nameof(WorldHapticRow.Signal), WorldValueDomain.Finite);
    /// <summary>A key light row's character.</summary>
    public static WorldValueField KeyLightCharacter { get; } = new(typeof(WorldKeyLightRow), nameof(WorldKeyLightRow.Character), WorldValueDomain.Finite);
    /// <summary>A key light row's lit gate.</summary>
    public static WorldValueField KeyLightLit { get; } = new(typeof(WorldKeyLightRow), nameof(WorldKeyLightRow.Lit), WorldValueDomain.Finite);
    /// <summary>A key light row's availability.</summary>
    public static WorldValueField KeyLightAvailable { get; } = new(typeof(WorldKeyLightRow), nameof(WorldKeyLightRow.Available), WorldValueDomain.Finite);
    /// <summary>A key light row's flash trigger.</summary>
    public static WorldValueField KeyLightFlashSignal { get; } = new(typeof(WorldKeyLightRow), nameof(WorldKeyLightRow.FlashSignal), WorldValueDomain.Finite);
    /// <summary>A highlight row's trigger.</summary>
    public static WorldValueField HighlightSignal { get; } = new(typeof(WorldHighlightRow), nameof(WorldHighlightRow.Signal), WorldValueDomain.Finite);
    /// <summary>A seat's heading-frame condition: nonzero resolves movement in the body's heading.</summary>
    public static WorldValueField SeatHeadingFrame { get; } = new(typeof(WorldSeatViewControl), nameof(WorldSeatViewControl.HeadingFrame), WorldValueDomain.Finite);
    /// <summary>A placement's shift along world X, in metres.</summary>
    public static WorldValueField ShiftX { get; } = new(typeof(WorldPlacementShift), nameof(WorldPlacementShift.X), WorldValueDomain.Finite);
    /// <summary>A placement's shift along world Y, in metres.</summary>
    public static WorldValueField ShiftY { get; } = new(typeof(WorldPlacementShift), nameof(WorldPlacementShift.Y), WorldValueDomain.Finite);
    /// <summary>A placement's shift along world Z, in metres.</summary>
    public static WorldValueField ShiftZ { get; } = new(typeof(WorldPlacementShift), nameof(WorldPlacementShift.Z), WorldValueDomain.Finite);
    /// <summary>A placement turn's clock, in the clock's own unit.</summary>
    public static WorldValueField TurnClock { get; } = new(typeof(WorldPlacementTurn), nameof(WorldPlacementTurn.Clock), WorldValueDomain.Finite);
    /// <summary>A placement turn's turns per clock unit; negative turns the other way.</summary>
    public static WorldValueField TurnRate { get; } = new(typeof(WorldPlacementTurn), nameof(WorldPlacementTurn.Rate), WorldValueDomain.Finite);
    /// <summary>A placement turn's phase, in turns.</summary>
    public static WorldValueField TurnPhase { get; } = new(typeof(WorldPlacementTurn), nameof(WorldPlacementTurn.Phase), WorldValueDomain.Finite);
    /// <summary>A net's local ticks per world tick; a rate at or below zero holds the net still
    /// (<c>FixedTickConversion.LocalTicks</c>), so every finite number has a meaning.</summary>
    public static WorldValueField NetLocalTimeRate { get; } = new(typeof(WorldPlacementNet), nameof(WorldPlacementNet.LocalTimeRate), WorldValueDomain.Finite);
    /// <summary>A net opening's condition: nonzero parts the net.</summary>
    public static WorldValueField NetOpeningBy { get; } = new(typeof(WorldNetOpening), nameof(WorldNetOpening.By), WorldValueDomain.Finite);
    // An aim's numbers are read on the authority and in the seat's view alike (WorldAimEvaluation.Cells.Number), each
    // converted to fixed point, which saturates, so every finite number has a meaning.
    /// <summary>An aim's condition: positive holds the aim for the body.</summary>
    public static WorldValueField AimWhen { get; } = new(typeof(WorldAim), nameof(WorldAim.When), WorldValueDomain.Finite);
    /// <summary>The degrees an aim's rest adds to its template's yaw, or the yaw itself; any angle wraps to a turn.</summary>
    public static WorldValueField AimRestYawDegrees { get; } = new(typeof(WorldAimRest), nameof(WorldAimRest.YawDegrees), WorldValueDomain.Finite);
    /// <summary>An aim's rest's uniform scale; zero or less takes the template's.</summary>
    public static WorldValueField AimRestScale { get; } = new(typeof(WorldAimRest), nameof(WorldAimRest.Scale), WorldValueDomain.Finite);
    /// <summary>An aim's rest's snap condition: positive snaps the position to the lattice and the yaw to its step.</summary>
    public static WorldValueField AimRestSnap { get; } = new(typeof(WorldAimRest), nameof(WorldAimRest.Snap), WorldValueDomain.Finite);
    /// <summary>The angle an aim's rest snaps its yaw to, in degrees; zero or less leaves the yaw free.</summary>
    public static WorldValueField AimRestAngleStepDegrees { get; } = new(typeof(WorldAimRest), nameof(WorldAimRest.AngleStepDegrees), WorldValueDomain.Finite);
    /// <summary>An aim's rest's surface condition: positive stands the creation on the surface it meets.</summary>
    public static WorldValueField AimRestSurface { get; } = new(typeof(WorldAimRest), nameof(WorldAimRest.Surface), WorldValueDomain.Finite);
    /// <summary>An aim's rest's own-yaw condition: positive makes its yaw degrees the yaw itself.</summary>
    public static WorldValueField AimRestOwnYaw { get; } = new(typeof(WorldAimRest), nameof(WorldAimRest.OwnYaw), WorldValueDomain.Finite);
    // A seat's marks read their numbers through the same cells as its aims (WorldFramePresenter's editor marks).
    /// <summary>A marks row's condition: positive draws the row for the seat's body.</summary>
    public static WorldValueField MarksWhen { get; } = new(typeof(WorldMarks), nameof(WorldMarks.When), WorldValueDomain.Finite);
    /// <summary>A marks lattice's condition: positive draws the lattice.</summary>
    public static WorldValueField MarksLatticeShown { get; } = new(typeof(WorldMarksLattice), nameof(WorldMarksLattice.Shown), WorldValueDomain.Finite);
    /// <summary>A marks lattice's mode (<see cref="WorldMarksLatticeMode"/>): its reader truncates the number and clamps it
    /// to the modes, so every finite number names one.</summary>
    public static WorldValueField MarksLatticeMode { get; } = new(typeof(WorldMarksLattice), nameof(WorldMarksLattice.Mode), WorldValueDomain.Finite);
    /// <summary>A marks lattice's fixed plane height, in metres.</summary>
    public static WorldValueField MarksLatticePlaneY { get; } = new(typeof(WorldMarksLattice), nameof(WorldMarksLattice.PlaneY), WorldValueDomain.Finite);
    /// <summary>A marks ghost's refusal condition: positive reads the ghost refused.</summary>
    public static WorldValueField MarksGhostRefused { get; } = new(typeof(WorldMarksGhost), nameof(WorldMarksGhost.Refused), WorldValueDomain.Finite);

    /// <summary>Returns the field a model member declares.</summary>
    /// <param name="owner">The model type that declares the member.</param>
    /// <param name="member">The member's CLR name.</param>
    /// <returns>The field, or <see langword="null"/> when the member is no bindable presentation scalar.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> or <paramref name="member"/> is
    /// <see langword="null"/>.</exception>
    public static WorldValueField? Of(Type owner, string member) {
        ArgumentNullException.ThrowIfNull(argument: owner);
        ArgumentNullException.ThrowIfNull(argument: member);

        return (Lookup.ByMember.TryGetValue(
            key: (owner, member),
            value: out var field
        )
            ? field
            : null);
    }

    /// <summary>Gets every field, in declaration order.</summary>
    public static IReadOnlyList<WorldValueField> All { get; } = [
        SpeakerGain,
        RenderLane,
        IndirectLights, IndirectEmission, IndirectScreens, IndirectSky, IndirectFeedback, IndirectIntensity, IndirectContact,
        LightBounce,
        DirectionalIlluminance,
        DirectionalTemperature,
        DirectionalAngularRadius,
        PanelIntensity,
        PanelBlur,
        EnvironmentAmbient,
        EnvironmentReflection,
        ExposureHold,
        ExposureEv100,
        ExposureMinimum,
        ExposureMaximum,
        ExposureCompensation,
        ExposureLow,
        RimLuminance,
        RimPower,
        PointIntensity,
        PointPower,
        PointTemperature,
        TubeIntensity,
        TubePower,
        TubeTemperature,
        SpotIntensity,
        SpotPower,
        SpotTemperature,
        SpotAngle,
        SpotInnerAngle,
        SkyLayerLuminance,
        FogLuminance,
        MediumLuminance,
        ParticleDensity,
        ParticleLuminance,
        OccluderRadius,
        OccluderWeight,
        CurvatureCavity,
        CurvatureRim,
        CurvatureInk,
        CurvatureInkLow,
        CurvatureInkHigh,
        StopElevation,
        DiscRadius,
        DiscIntensity,
        StarBrightness,
        TwinkleShare,
        TwinkleDepth,
        TwinkleRate,
        CloudCoverage,
        CloudSoftness,
        CloudScale,
        CloudSpin,
        CloudCurl,
        FogDensity,
        FogAnisotropy,
        AirBase,
        AirFalloff,
        HazeAmount,
        HazeAnisotropy,
        MediumSurface,
        MediumExtinction,
        SkyLayerOpacity,
        SkyLayerTurn,
        SkyLayerTilt,
        AuroraIntensity,
        AuroraBase,
        AuroraHeight,
        AuroraFold,
        NoiseCoverage,
        PanoramaIntensity,
        ScrimAlpha,
        GlowRingAlpha,
        GlowHaloAlpha,
        GlowNeutralRingAlpha,
        GlowNeutralHaloAlpha,
        MarkerChipAlpha,
        MarkerRingAlpha,
        VolumeSoftness,
        GlassShadowDensity,
        GlassCastsColor,
        OrbitYaw,
        OrbitPitch,
        FirstPersonActive,
        ClearanceCutaway,
        ClearanceEyeRadius,
        ClearanceSurfaceSkin,
        ClearanceMaxRise,
        ClearanceMinimumBoom,
        ClearanceFadeStart,
        ClearanceFadeEnd,
        ClearanceCloseTargetStart,
        ClearanceCloseTargetFull,
        ClearanceNearMargin,
        ClearanceRetractionSkin,
        ClearanceObstructedTargetSkin,
        CutSurface,
        CutSkin,
        CutReach,
        CutHold,
        CutRadius,
        CutSpread,
        CutLeadFieldOfView,
        PathFraction,
        FieldOfView,
        BlendWeight,
        SelectKey,
        BoundPointX,
        BoundPointY,
        BoundPointZ,
        SeatFramingWhen,
        HapticLow,
        HapticHigh,
        HapticSignal,
        KeyLightCharacter,
        KeyLightLit,
        KeyLightAvailable,
        KeyLightFlashSignal,
        HighlightSignal,
        SeatHeadingFrame,
        ShiftX,
        ShiftY,
        ShiftZ,
        TurnClock,
        TurnRate,
        TurnPhase,
        NetLocalTimeRate,
        NetOpeningBy,
        AimWhen,
        AimRestYawDegrees,
        AimRestScale,
        AimRestSnap,
        AimRestAngleStepDegrees,
        AimRestSurface,
        AimRestOwnYaw,
        MarksWhen,
        MarksLatticeShown,
        MarksLatticeMode,
        MarksLatticePlaneY,
        MarksGhostRefused,
    ];

    // Built on first lookup, once every field and All have initialized.
    private static class Lookup {
        public static readonly FrozenDictionary<(Type Owner, string Member), WorldValueField> ByMember = All.ToFrozenDictionary(keySelector: static field => (field.Owner, field.Member));
    }
}
