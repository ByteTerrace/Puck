using Puck.Commands;
using Puck.Networking;
using Puck.Physics;
using Puck.World;
using Puck.World.Protocol;
using Puck.World.Server;

// The wire forms of the types this assembly's wire records hold whose codecs are written by hand: a validated or
// conditional encoding (a kind table, a closed union, a principal the live wire forbids), or a type of an assembly
// whose own records cannot reach the codecs its members need. A record member of one of these types is sent through
// the codec named here, sized by its sizer, and counted against its fewest bytes (WireRecordGenerator).
[assembly: WireLeaf(typeof(Grantee), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteCheckpointGrantee), nameof(WorldAuthorityCheckpointCodec.ReadCheckpointGrantee), nameof(WorldAuthorityCheckpointCodec.CheckpointGranteeSize), 1)]
[assembly: WireLeaf(typeof(WorldChannelSelection), typeof(WorldGrantWire), nameof(WorldGrantWire.WriteChannelSelection), nameof(WorldGrantWire.ReadChannelSelection), nameof(WorldGrantWire.ChannelSelectionSize), WorldGrantWire.ChannelSelectionMinimumBytes)]
[assembly: WireShape(typeof(ControlApplication), Cap = WireLimits.MaxStringBytes)]
[assembly: WireLeaf(typeof(PlayerIntent), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteIntent), nameof(WorldWireCodec.ReadIntent), nameof(WorldWireCodec.IntentSize), WorldWireCodec.IntentMinimumBytes)]
[assembly: WireLeaf(typeof(IntentSource), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteIntentSource), nameof(WorldWireCodec.ReadIntentSource), nameof(WorldWireCodec.IntentSourceSize), 1)]
[assembly: WireLeaf(typeof(Principal), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteCheckpointPrincipal), nameof(WorldAuthorityCheckpointCodec.ReadCheckpointPrincipal), nameof(WorldAuthorityCheckpointCodec.CheckpointPrincipalSize), 1)]
[assembly: WireLeaf(typeof(WorldTimedBodyMove), typeof(WorldTimedBodyMove), nameof(WorldTimedBodyMove.Write), nameof(WorldTimedBodyMove.Read), nameof(WorldTimedBodyMove.Size), 1)]
[assembly: WireLeaf(typeof(WorldBodyStrike), typeof(WorldBodyStrike), nameof(WorldBodyStrike.Write), nameof(WorldBodyStrike.Read), nameof(WorldBodyStrike.Size), 1)]
[assembly: WireLeaf(typeof(WorldCapability), typeof(WorldGrantWire), nameof(WorldGrantWire.WriteCapability), nameof(WorldGrantWire.ReadCapability), nameof(WorldGrantWire.CapabilitySize), 1)]
[assembly: WireLeaf(typeof(GrantSubject), typeof(WorldGrantWire), nameof(WorldGrantWire.WriteSubject), nameof(WorldGrantWire.ReadSubject), nameof(WorldGrantWire.SubjectSize), WorldGrantWire.SubjectMinimumBytes)]
[assembly: WireLeaf(typeof(WorldIdentityProjection), typeof(WorldIdentityProjectionWire), nameof(WorldIdentityProjectionWire.Write), nameof(WorldIdentityProjectionWire.Read), nameof(WorldIdentityProjectionWire.Size), WorldIdentityProjectionWire.MinimumBytes)]
[assembly: WireShape(typeof(FixedTetherConstraintState))]
// A body section's live integrators, followers and tether: the section is their one store, so it holds them as the
// step runs them and their wire forms are their remainders and raws.
[assembly: WireLeaf(typeof(Puck.Maths.FixedRateAccumulator), typeof(WorldBodySectionWire), nameof(WorldBodySectionWire.WriteRate), nameof(WorldBodySectionWire.ReadRate), nameof(WorldBodySectionWire.RateSize), WorldBodySectionWire.RateBytes)]
[assembly: WireLeaf(typeof(Puck.Maths.FixedVector3RateAccumulator), typeof(WorldBodySectionWire), nameof(WorldBodySectionWire.WriteVectorRate), nameof(WorldBodySectionWire.ReadVectorRate), nameof(WorldBodySectionWire.VectorRateSize), WorldBodySectionWire.VectorRateBytes)]
[assembly: WireLeaf(typeof(FixedTetherConstraint), typeof(WorldBodySectionWire), nameof(WorldBodySectionWire.WriteTether), nameof(WorldBodySectionWire.ReadTether), nameof(WorldBodySectionWire.TetherSize), WorldBodySectionWire.TetherBytes)]
[assembly: WireShape(typeof(Puck.Maths.SecondOrderState))]
[assembly: WireShape(typeof(Puck.Maths.SecondOrderState3))]
[assembly: WireShape(typeof(Puck.Physics.Fields.FieldLattice.Checkpoint))]
[assembly: WireShapeMember(typeof(Puck.Physics.Fields.FieldLattice.Checkpoint), nameof(Puck.Physics.Fields.FieldLattice.Checkpoint.Raw), Cap = WorldFieldCapacity.MaxFields, ElementCap = WorldFieldCapacity.MaxCells)]
[assembly: WireShape(typeof(FixedNetState), Cap = (WorldPlacementNet.MaxNodesPerEdge * WorldPlacementNet.MaxNodesPerEdge))]

// The server section's leaves: WorldSubmissionCodec's own blocks, the live wire's submission and rebuild origin, the
// arena's validated key, and the journal's two entry forms.
[assembly: WireLeaf(typeof(WorldMutation), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteCommittedMutation), nameof(WorldAuthorityCheckpointCodec.ReadCommittedMutation), nameof(WorldAuthorityCheckpointCodec.CommittedMutationSize), WorldAuthorityCheckpointCodec.LeafBlockMinimumBytes)]
[assembly: WireLeaf(typeof(WorldRebuildRequest), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteRebuildRequest), nameof(WorldAuthorityCheckpointCodec.ReadRebuildRequest), nameof(WorldAuthorityCheckpointCodec.RebuildRequestSize), WorldAuthorityCheckpointCodec.LeafBlockMinimumBytes)]
[assembly: WireLeaf(typeof(WorldCommand), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteCommand), nameof(WorldAuthorityCheckpointCodec.ReadCommand), nameof(WorldAuthorityCheckpointCodec.CommandSize), WorldAuthorityCheckpointCodec.LeafBlockMinimumBytes)]
[assembly: WireLeaf(typeof(IntentSubmission), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteIntentSubmission), nameof(WorldAuthorityCheckpointCodec.ReadIntentSubmission), nameof(WorldAuthorityCheckpointCodec.IntentSubmissionSize), WorldWireCodec.IntentMinimumBytes)]
[assembly: WireLeaf(typeof(WorldRebuildOrigin), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteRebuildOrigin), nameof(WorldWireCodec.ReadRebuildOrigin), nameof(WorldWireCodec.RebuildOriginSize), 1)]
[assembly: WireLeaf(typeof(CellName), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteArenaKey), nameof(WorldAuthorityCheckpointCodec.ReadArenaKey), nameof(WorldAuthorityCheckpointCodec.ArenaKeySize), WorldAuthorityCheckpointCodec.ArenaKeyMinimumBytes)]
[assembly: WireLeaf(typeof(WorldJournalEntry), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteJournalEntry), nameof(WorldAuthorityCheckpointCodec.ReadJournalEntry), nameof(WorldAuthorityCheckpointCodec.JournalEntrySize), WorldAuthorityCheckpointCodec.JournalEntryMinimumBytes)]
[assembly: WireLeaf(typeof(MutationDrawHistory), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteDrawHistory), nameof(WorldAuthorityCheckpointCodec.ReadDrawHistory), nameof(WorldAuthorityCheckpointCodec.DrawHistorySize), (2 * sizeof(int)))]
[assembly: WireShape(typeof(WorldDocumentSubmission), Cap = WireLimits.MaxStringBytes)]
[assembly: WireShape(typeof(WorldDocumentSubmissionReceipt), Cap = WireLimits.MaxStringBytes)]
[assembly: WireShape(typeof(PrivateDrawWord))]
[assembly: WireShape(typeof(ClosedBitset256))]
[assembly: WireShape(typeof(WorldDrawPositions), CheckHost = typeof(WorldAuthorityCheckpointCodec), Check = nameof(WorldAuthorityCheckpointCodec.CheckDrawPositions))]
[assembly: WireShapeMember(typeof(WorldDrawPositions), nameof(WorldDrawPositions.Sites), Cap = StateCapacity.MaxRows, StringCap = WireLimits.MaxStringBytes)]

// The input runtime's leaves: the live wire's own interval, barrier, source and event codecs.
[assembly: WireLeaf(typeof(WorldInputInterval), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteInputInterval), nameof(WorldWireCodec.ReadInputInterval), nameof(WorldWireCodec.InputIntervalSize), WorldWireCodec.InputIntervalMinimumBytes)]
[assembly: WireLeaf(typeof(WorldInputSwitch), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteInputSwitch), nameof(WorldWireCodec.ReadInputSwitch), nameof(WorldWireCodec.InputSwitchSize), WorldWireCodec.InputSwitchMinimumBytes)]
[assembly: WireLeaf(typeof(WorldInputSource), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteInputSource), nameof(WorldWireCodec.ReadInputSource), nameof(WorldWireCodec.InputSourceSize), WorldWireCodec.InputSourceMinimumBytes)]
[assembly: WireLeaf(typeof(WorldInputEvent), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteInputEvent), nameof(WorldWireCodec.ReadInputEvent), nameof(WorldWireCodec.InputEventSize), WorldWireCodec.InputEventBytes)]
[assembly: WireShape(typeof(WorldInputRecord))]
[assembly: WireShape(typeof(WorldInputHold))]
[assembly: WireShape(typeof(WorldInputSourceState))]
[assembly: WireShape(typeof(WorldInputSeatState), Cap = WireLimits.MaxStringBytes)]

// The arena image and its undo history. State text is UTF-16 code units, isolated surrogates included, which UTF-8
// cannot carry. A text value is bounded by a text cell's length ceiling; a row or cell name has no length rule, so it
// is bounded by the arena's byte ceiling.
[assembly: WireShape(typeof(ArenaSnapshot), CheckHost = typeof(WorldAuthorityCheckpointCodec), Check = nameof(WorldAuthorityCheckpointCodec.CheckArenaKeys))]
[assembly: WireShapeMember(typeof(ArenaSnapshot), nameof(ArenaSnapshot.Capacities), Cap = StateCapacity.MaxRows)]
[assembly: WireShapeMember(typeof(ArenaSnapshot), nameof(ArenaSnapshot.Keys), Cap = StateCapacity.MaxCellKeys)]
[assembly: WireShapeMember(typeof(ArenaSnapshot), nameof(ArenaSnapshot.Numbers), Cap = StateCapacity.MaxCells)]
[assembly: WireShapeMember(typeof(ArenaSnapshot), nameof(ArenaSnapshot.Text), Cap = StateCapacity.MaxCells)]
[assembly: WireShapeMember(typeof(ArenaSnapshot), nameof(ArenaSnapshot.Visibility), Cap = (StateCapacity.MaxRows + StateCapacity.MaxCells))]
[assembly: WireShapeMember(typeof(ArenaSnapshot), nameof(ArenaSnapshot.Observations), Cap = (StateCapacity.MaxRows + StateCapacity.MaxCells))]
[assembly: WireShapeMember(typeof(ArenaSnapshot), nameof(ArenaSnapshot.Vectors), Cap = ((int)ArenaCapacity.MaxBytes))]
[assembly: WireShape(typeof(ArenaScopeSnapshot))]
[assembly: WireShapeMember(typeof(ArenaScopeSnapshot), nameof(ArenaScopeSnapshot.Rows), Cap = StateCapacity.MaxRows)]
[assembly: WireShapeMember(typeof(ArenaScopeSnapshot), nameof(ArenaScopeSnapshot.Capacities), Cap = StateCapacity.MaxRows)]
[assembly: WireShapeMember(typeof(ArenaScopeSnapshot), nameof(ArenaScopeSnapshot.CellStarts), Cap = (StateCapacity.MaxRows + 1))]
[assembly: WireShapeMember(typeof(ArenaScopeSnapshot), nameof(ArenaScopeSnapshot.MaskWordStarts), Cap = (StateCapacity.MaxRows + 1))]
[assembly: WireShapeMember(typeof(ArenaScopeSnapshot), nameof(ArenaScopeSnapshot.Numbers), Cap = StateCapacity.MaxCells)]
[assembly: WireShapeMember(typeof(ArenaScopeSnapshot), nameof(ArenaScopeSnapshot.Text), Cap = StateCapacity.MaxCells)]
[assembly: WireShapeMember(typeof(ArenaScopeSnapshot), nameof(ArenaScopeSnapshot.Visibility), Cap = (StateCapacity.MaxRows + StateCapacity.MaxCells))]
[assembly: WireShapeMember(typeof(ArenaScopeSnapshot), nameof(ArenaScopeSnapshot.Observations), Cap = (StateCapacity.MaxRows + StateCapacity.MaxCells))]
[assembly: WireShape(typeof(ArenaNumberImage))]
[assembly: WireShape(typeof(ArenaTextImage))]
[assembly: WireShapeMember(typeof(ArenaTextImage), nameof(ArenaTextImage.Value), Cap = (StateCapacity.MaxTextValueLength * sizeof(char)), Text = WireText.Utf16)]
[assembly: WireShape(typeof(ArenaVisibilityImage))]
[assembly: WireShape(typeof(ArenaObservationImage))]
[assembly: WireShape(typeof(StateObservation))]
[assembly: WireShape(typeof(StateVisibility))]
[assembly: WireShapeMember(typeof(StateVisibility), nameof(StateVisibility.Readers), Cap = StateCapacity.MaxVisibilityReaders, StringCap = (StateCapacity.MaxVisibilityReaderLength * sizeof(char)), Text = WireText.Utf16)]
[assembly: WireShapeMember(typeof(StateVisibility), nameof(StateVisibility.ReadersFrom), Cap = ((int)ArenaCapacity.MaxBytes), Text = WireText.Utf16)]
[assembly: WireShape(typeof(ArenaUndoSnapshot))]
[assembly: WireShapeMember(typeof(ArenaUndoSnapshot), nameof(ArenaUndoSnapshot.Groups), Cap = WorldAuthorityCheckpointCodec.MaxUndoEntries)]
[assembly: WireShape(typeof(ArenaUndoGroupSnapshot), CheckHost = typeof(WorldAuthorityCheckpointCodec), Check = nameof(WorldAuthorityCheckpointCodec.CheckUndoGroup))]
[assembly: WireShapeMember(typeof(ArenaUndoGroupSnapshot), nameof(ArenaUndoGroupSnapshot.Name), Cap = WireLimits.MaxStringBytes)]
[assembly: WireShapeMember(typeof(ArenaUndoGroupSnapshot), nameof(ArenaUndoGroupSnapshot.Rows), Cap = StateCapacity.MaxRows)]
[assembly: WireShapeMember(typeof(ArenaUndoGroupSnapshot), nameof(ArenaUndoGroupSnapshot.Segments), Cap = WorldAuthorityCheckpointCodec.MaxUndoEntries)]
[assembly: WireShape(typeof(ArenaUndoSegmentSnapshot))]
[assembly: WireShapeMember(typeof(ArenaUndoSegmentSnapshot), nameof(ArenaUndoSegmentSnapshot.Entries), Cap = WorldAuthorityCheckpointCodec.MaxUndoEntries)]
[assembly: WireShape(typeof(ArenaUndoEntrySnapshot))]
[assembly: WireShapeMember(typeof(ArenaUndoEntrySnapshot), nameof(ArenaUndoEntrySnapshot.Text), Cap = (StateCapacity.MaxTextValueLength * sizeof(char)), Text = WireText.Utf16)]
[assembly: WireShapeMember(typeof(ArenaUndoEntrySnapshot), nameof(ArenaUndoEntrySnapshot.MemberKey), Cap = ((int)ArenaCapacity.MaxBytes), Text = WireText.Utf16)]
[assembly: WireShapeMember(typeof(ArenaUndoEntrySnapshot), nameof(ArenaUndoEntrySnapshot.Components), Cap = StateCapacity.MaxVectorDimensions)]

// The search section's suspended jobs. Puck.State.Search holds no wire vocabulary, so its shapes are declared here. A
// job's tables grow with the search it runs, bounded by the section's byte budget.
[assembly: WireShape(typeof(ArenaSearchLevelCheckpoint), Cap = WorldAuthorityCheckpointCodec.MaxSectionElements)]
[assembly: WireShape(typeof(ArenaSearchScopeCheckpoint))]
[assembly: WireShape(typeof(ArenaSearchTreeCheckpoint), Cap = WorldAuthorityCheckpointCodec.MaxSectionElements)]
[assembly: WireShape(typeof(ArenaSearchHeadroom))]
[assembly: WireShape(typeof(ArenaSearchJobCheckpoint), Cap = WorldAuthorityCheckpointCodec.MaxSectionElements)]
[assembly: WireShapeMember(typeof(ArenaSearchJobCheckpoint), nameof(ArenaSearchJobCheckpoint.Name), Cap = WireLimits.MaxStringBytes)]
