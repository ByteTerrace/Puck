using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// The word layout of the frame's sampled table (<c>sdfFrameSampled</c>, <see cref="SdfWorldPackage.FrameSampled"/>): the
/// sampled values the render passes read at draw time, as the bake's table holds the values a bake job samples. It opens
/// with <see cref="TableHeaderWords"/> words: the frame's form band count, the word its bands start at, the motes
/// they generate together and how many of them are keyed by slots (<see cref="TableBandCountWord"/>, <see cref="TableBandBaseWord"/>,
/// <see cref="TableMoteTotalWord"/>, <see cref="TableSlotBandCountWord"/>). A word per handle of the frame's program (<see cref="SdfProgram.SampledFields"/>),
/// from <see cref="TableHeaderWords"/> on, names the word its entry starts at, or <see cref="None"/> for a handle no
/// render pass reads. A displacement's entry (<see cref="SdfProgram.Displacements"/>) is
/// <see cref="HeaderWords"/> words (<see cref="SdfDisplacement.WriteHeader"/>: its kind, then the kind's counts and float
/// words), then the frame's values and the previous frame's (<see cref="SdfDisplacement.Values"/>, a height field's one
/// float a column X fastest, a sheet's three a node row by row); <c>frame/sdf-mesh.hlsli</c> reads it through
/// <c>sdfMeshDisplaced</c>. Each form band (<c>SdfFormBand</c>) is <see cref="BandWords"/> words, the bands keyed by slots first, in the order of their first
/// slots, then those keyed by a displacement (<see cref="BandDisplacedFlag"/>), which <c>frame/sdf-form-band.hlsli</c> reads: the run, the side and seed, the sweep, the edge, the motes and the
/// draw rows the motes take their surface points from (<see cref="BandRowsWord"/>, at most <see cref="BandRowCapacity"/>).
/// Each particle emitter (<c>SdfParticleEmitter</c>) is <see cref="EmitterWords"/> words, which
/// <c>frame/sdf-particle-emitter.hlsli</c> reads; the drift that moves every frame is no part of the table, so a still
/// table stays still while particles fly (<see cref="SdfWorldPackage.ParticleDrift"/>). The shade fields
/// (<see cref="TableFieldBaseWord"/>) are the lattice rows the frame's shade programs read, which their <c>field</c> op
/// samples (<c>sdfShadeField</c>).
/// <see cref="SdfIsaHlsl"/> writes every constant into the kernels.
/// </summary>
public static class SdfFrameSampled {
    /// <summary>The word a handle with no entry holds, and a draw record's <see cref="SdfMeshRecord.DisplacementWord"/>
    /// when the draw is not displaced.</summary>
    public const uint None = 0xFFFFFFFFu;
    /// <summary>The words of a displacement entry's header (<see cref="SdfDisplacement.HeaderWords"/>).</summary>
    public const int HeaderWords = SdfDisplacement.HeaderWords;
    /// <summary>The kind word of a height field's entry (<see cref="SdfDisplacementKind.HeightField"/>).</summary>
    public const uint HeightFieldKind = (uint)SdfDisplacementKind.HeightField;
    /// <summary>The kind word of a sheet's entry (<see cref="SdfDisplacementKind.Sheet"/>).</summary>
    public const uint SheetKind = (uint)SdfDisplacementKind.Sheet;
    /// <summary>The reference height, in cells above a height field's origin, its baked reference stands at
    /// (<see cref="SdfHeightField.ReferenceCells"/>).</summary>
    public const int ReferenceCells = SdfHeightField.ReferenceCells;
    /// <summary>The words the table opens with, before its handle words.</summary>
    public const int TableHeaderWords = (TableLaneKeysWord + LaneKeyWords);
    /// <summary>The header word holding the word the frame's shade fields start at, or zero for a frame that carries
    /// none. The block opens with the field count, then <see cref="FieldHeaderWords"/> words a field, then each field's
    /// values, one float a cell in its lattice's cell order (X fastest, then the layers, then Z).</summary>
    public const int TableFieldBaseWord = 8;
    /// <summary>The first of the header's <see cref="LaneKeyWords"/> words naming the world render lanes, one a lane in
    /// lane order: the key of the lane's name (<c>SdfShadeOps.NameKey</c>), which a shade program's <c>lane</c> read
    /// finds it by (<c>sdfShadeLane</c>), or zero for a lane the world does not declare.</summary>
    public const int TableLaneKeysWord = 9;
    /// <summary>The world render lanes the header names (<c>SdfLanes.WorldCount</c>).</summary>
    public const int LaneKeyWords = SdfLanes.WorldCount;
    /// <summary>The most shade fields one frame carries: the rows its shade programs read with <c>field</c>.</summary>
    public const int MaxFields = SdfShadeOps.MaxFields;
    /// <summary>The words of a shade field's header.</summary>
    public const int FieldHeaderWords = 9;
    /// <summary>A shade field's key (<c>SdfShadeOps.NameKey</c> of the name its reads write).</summary>
    public const int FieldKeyWord = 0;
    /// <summary>The word a shade field's values start at, from the table's start.</summary>
    public const int FieldValuesWord = 1;
    /// <summary>A shade field's cells along X.</summary>
    public const int FieldColumnsWord = 2;
    /// <summary>A shade field's cells along Z.</summary>
    public const int FieldRowsWord = 3;
    /// <summary>A shade field's cells along Y, one for a ground lattice.</summary>
    public const int FieldLayersWord = 4;
    /// <summary>A shade field's lattice origin, three floats of metres from this word.</summary>
    public const int FieldOriginWord = 5;
    /// <summary>A shade field's cell edge, a float of metres.</summary>
    public const int FieldCellWord = 8;
    /// <summary>The header word holding the word the frame's ground window starts at, or zero for a frame that carries
    /// none.</summary>
    public const int TableGroundBaseWord = 7;
    /// <summary>The words a ground window opens with, before its heights: its west and north edges and its column edge,
    /// three floats of metres, its columns east and south, then the height of its highest surface.</summary>
    public const int GroundHeaderWords = 6;
    /// <summary>The height of a ground window's highest surface, a float of metres; <see cref="GroundNone"/> where no
    /// column holds one.</summary>
    public const int GroundHighestWord = 5;
    /// <summary>A ground window's west edge, a float of metres.</summary>
    public const int GroundMinXWord = 0;
    /// <summary>A ground window's north edge, a float of metres.</summary>
    public const int GroundMinZWord = 1;
    /// <summary>A ground window's column edge, a float of metres.</summary>
    public const int GroundCellWord = 2;
    /// <summary>A ground window's columns east.</summary>
    public const int GroundColumnsWord = 3;
    /// <summary>A ground window's columns south.</summary>
    public const int GroundRowsWord = 4;
    /// <summary>The height a ground window's column holds where no surface stands in it, and the height a reader takes
    /// outside the window: below every surface.</summary>
    public const float GroundNone = -3.0e38f;
    /// <summary>The header word holding the frame's particle emitter count (<see cref="MaxEmitters"/> at most).</summary>
    public const int TableEmitterCountWord = 4;
    /// <summary>The header word holding the word the first particle emitter starts at.</summary>
    public const int TableEmitterBaseWord = 5;
    /// <summary>The header word holding the particles every emitter generates together.</summary>
    public const int TableParticleTotalWord = 6;
    /// <summary>The most particle emitters one frame's table holds.</summary>
    public const int MaxEmitters = SdfParticles.MaxEmitters;
    /// <summary>The most particles one frame's emitters generate together in a view.</summary>
    public const int MaxParticles = SdfParticles.MaxParticles;
    /// <summary>The words of one particle emitter.</summary>
    public const int EmitterWords = 32;
    /// <summary>An emitter's particle count.</summary>
    public const int EmitterCountWord = 0;
    /// <summary>An emitter's first particle among the frame's.</summary>
    public const int EmitterFirstWord = 1;
    /// <summary>An emitter's seed.</summary>
    public const int EmitterSeedWord = 2;
    /// <summary>The axis (0, 1 or 2) an emitter's particles cross its cell fastest along: a particle takes new places on
    /// the other two each time it crosses the cell along this one.</summary>
    public const int EmitterAxisWord = 3;
    /// <summary>The steps of <see cref="EmitterSpeedSteps"/> an emitter's particles' speeds spread either side of
    /// one.</summary>
    public const int EmitterSpreadWord = 4;
    /// <summary>An emitter's flags (<see cref="EmitterLandsFlag"/>, <see cref="EmitterAnchoredFlag"/>,
    /// <see cref="EmitterAcceleratesFlag"/>).</summary>
    public const int EmitterFlagsWord = 5;
    /// <summary>The particles an emitter's particle throws where it lands, <see cref="MaxBurst"/> at most; zero throws
    /// none.</summary>
    public const int EmitterBurstCountWord = 6;
    /// <summary>The flag of an emitter whose particles land on the frame's ground window: one below the highest surface
    /// over it is not drawn.</summary>
    public const uint EmitterLandsFlag = 1u;
    /// <summary>The flag of an emitter whose cell stands at <see cref="EmitterAnchorWord"/> in the world: every view
    /// draws that one cell, and none of its copies.</summary>
    public const uint EmitterAnchoredFlag = 2u;
    /// <summary>The flag of an emitter whose particles start each crossing of the fastest axis at rest and gather speed
    /// steadily, crossing in the time a steady one would.</summary>
    public const uint EmitterAcceleratesFlag = 4u;
    /// <summary>The centre of an anchored emitter's cell, three floats of world metres.</summary>
    public const int EmitterAnchorWord = 28;
    /// <summary>The turn of an emitter's cell about the world's up, a float of radians; the extent and velocity words are
    /// the turned cell's.</summary>
    public const int EmitterYawWord = 7;
    /// <summary>The vector, in the program's words, of the binding of the shade program an emitter's particles shade with
    /// (two vectors: its range and its readiness), or zero for the engine's response.</summary>
    public const int EmitterShadeWord = 31;
    /// <summary>The most particles one landing throws.</summary>
    public const int MaxBurst = SdfParticles.MaxBurst;
    /// <summary>What a landing throws, four floats: the seconds each thrown particle flies, the speed it leaves at in
    /// metres a second, the share of that speed that is upward, and the acceleration that pulls it down in metres a
    /// second squared.</summary>
    public const int EmitterBurstWord = 24;
    /// <summary>The half extents of an emitter's cell, three floats of metres, then the seconds a particle's streak
    /// covers.</summary>
    public const int EmitterExtentWord = 8;
    /// <summary>An emitter's velocity, three floats of metres a second, then a particle's width in metres.</summary>
    public const int EmitterVelocityWord = 12;
    /// <summary>The share of the light reaching a particle that it returns toward the eye, three floats, then the share
    /// of the cell's half extent its light fades to nothing over at the cell's faces.</summary>
    public const int EmitterScatterWord = 16;
    /// <summary>The light a particle emits, three floats of nits, then the Henyey-Greenstein anisotropy it returns each
    /// light's by.</summary>
    public const int EmitterEmissionWord = 20;
    /// <summary>The steps a particle's speed is quantized to: its speed is the emitter's times one plus a whole number
    /// of steps over this, so its place is an exact closed form of the emitter's drift
    /// (<see cref="EmitterWrapPeriod"/>).</summary>
    public const int EmitterSpeedSteps = 256;
    /// <summary>The period an emitter's whole cell crossings are counted modulo: the square of
    /// <see cref="EmitterSpeedSteps"/>, the least period at which a particle of any speed step finds both its place in
    /// the cell and how many times it has crossed it, modulo the steps.</summary>
    public const int EmitterWrapPeriod = (EmitterSpeedSteps * EmitterSpeedSteps);
    /// <summary>The header word holding the frame's form band count.</summary>
    public const int TableBandCountWord = 0;
    /// <summary>The header word holding the word the first form band starts at.</summary>
    public const int TableBandBaseWord = 1;
    /// <summary>The header word holding the motes every form band generates together.</summary>
    public const int TableMoteTotalWord = 2;
    /// <summary>The header word holding how many of the bands lead the list keyed by a run of slots, in the order of their
    /// first slots; the bands after them are keyed by a displacement handle (<see cref="BandDisplacedFlag"/>).</summary>
    public const int TableSlotBandCountWord = 3;
    /// <summary>The most form bands one frame's table holds.</summary>
    public const int MaxBands = 512;
    /// <summary>The most motes one frame's form bands generate together.</summary>
    public const int MaxMotes = (1 << 18);
    /// <summary>The words of one form band.</summary>
    public const int BandWords = 40;
    /// <summary>The most draw rows a form band's motes take surface points from.</summary>
    public const int BandRowCapacity = 8;
    /// <summary>A form band's first slot.</summary>
    public const int BandFirstSlotWord = 0;
    /// <summary>A form band's slot count.</summary>
    public const int BandSlotCountWord = 1;
    /// <summary>A form band's flags (<see cref="BandSweptFlag"/>, <see cref="BandPartedFlag"/>,
    /// <see cref="BandWholeFlag"/>).</summary>
    public const int BandFlagsWord = 2;
    /// <summary>A form band's seed.</summary>
    public const int BandSeedWord = 3;
    /// <summary>A form band's origin, three floats, then its start along its axis.</summary>
    public const int BandOriginWord = 4;
    /// <summary>A form band's unit axis, three floats, then its end along it.</summary>
    public const int BandAxisWord = 8;
    /// <summary>A form band's edge light, three floats of nits, then the edge's width.</summary>
    public const int BandEdgeWord = 12;
    /// <summary>A form band's roughness, then its noise frequency, its elapsed seconds and its sweep's seconds.</summary>
    public const int BandSweepWord = 16;
    /// <summary>A form band's mote light, three floats of nits, then a mote's diameter.</summary>
    public const int BandMoteLightWord = 20;
    /// <summary>A form band's mote count, then its first mote among the frame's, a mote's life in seconds and its drift
    /// speed.</summary>
    public const int BandMoteWord = 24;
    /// <summary>A form band's mote rise, then its swirl, then its draw row count.</summary>
    public const int BandMotionWord = 28;
    /// <summary>A form band's first draw row; <see cref="BandRowCapacity"/> words.</summary>
    public const int BandRowsWord = 32;
    /// <summary>The flag of a form band whose run is drawn where its front has passed (a materializing run).</summary>
    public const uint BandSweptFlag = 1u;
    /// <summary>The flag of a form band whose run's slots move apart (a form shed or assembled piece by piece): a draw
    /// blending several of its slots, a skinned seam, would stretch between them, so it is not drawn.</summary>
    public const uint BandPartedFlag = 2u;
    /// <summary>The flag of a form band that cuts nothing: its run stays whole while its edge glows on both sides of the
    /// front and its motes leave the surface the front crosses (a shell flaring, a strand parting).</summary>
    public const uint BandWholeFlag = 4u;
    /// <summary>The flag of a form band keyed by the displacement its draws ride rather than a run of slots: its
    /// <see cref="BandFirstSlotWord"/> holds the displacement's handle (a draw record's
    /// <see cref="SdfMeshRecord.DisplacementWord"/>).</summary>
    public const uint BandDisplacedFlag = 8u;
    /// <summary>The flag of a form band whose front is a sphere about its origin, its start and end radii, rather than a
    /// plane along its axis.</summary>
    public const uint BandRadialFlag = 16u;
}
