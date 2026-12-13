namespace Puck.World.Server;

public sealed partial class WorldDocument {
    // What each compiled product was last built from, recorded by the build itself (WorldDocumentReads): the render
    // envelope's fit, the addon host's and the machine host's prepares. Null until a recorded build, which a plan reads
    // as every part, so a product never stands stale for want of a recording. The population records its own
    // (WorldPopulation.BuiltFrom), and the solid field's is derived from the field it holds (SolidInputs).
    private WorldDocumentInputs? m_envelopeInputs;
    private long m_envelopeRevision;
    private WorldDocumentInputs? m_addonInputs;
    private WorldDocumentInputs? m_machineInputs;
    private WorldDocumentInputs? m_solidInputs;

    /// <summary>Returns which compiled products an install of <paramref name="candidate"/> over
    /// <paramref name="previous"/> rebuilds: each product whose recorded inputs hold a part the candidate changed.</summary>
    /// <remarks>The one rule a mutation's install, a reload's install and an undo's replay share. A product's inputs
    /// are what its last build read of the document, so a product built from no part the candidate changed would be
    /// built again into the same product, and is kept.</remarks>
    /// <param name="previous">The document the candidate was made from: the live document, or the document a mutation
    /// composed over.</param>
    /// <param name="candidate">The candidate.</param>
    /// <param name="whole">Whether the install replaces the document whole (a load or a reset), which changes every
    /// part.</param>
    /// <returns>The plan.</returns>
    internal WorldProductPlan PlanProducts(WorldDefinition previous, WorldDefinition candidate, bool whole = false) {
        var changed = (whole ? WorldDocumentInputs.All : WorldDocumentInputs.Changed(after: candidate, before: previous));
        var solids = changed.Intersect(other: SolidInputsOf(definition: previous));

        if (changed.Contains(input: WorldDocumentInput.StateWorld) && (SamplesCover(definition: previous) != SamplesCover(definition: candidate))) {
            solids = solids.With(input: WorldDocumentInput.StateWorld);
        }

        return new WorldProductPlan(
            Addons: changed.Intersect(other: (m_addonInputs ?? WorldDocumentInputs.All)),
            Changed: changed,
            Envelope: changed.Intersect(other: EnvelopeInputs),
            Input: changed.Intersect(other: Host.Input.BuiltFrom),
            Machines: changed.Intersect(other: (m_machineInputs ?? WorldDocumentInputs.All)),
            Population: changed.Intersect(other: Host.Population.BuiltFrom),
            Solids: solids,
            // A rebuilt field reaches the population, which compiles its contact and line-of-sight consumers from
            // it, whenever the field it builds or replaces is one: the field is built when the candidate needs one,
            // and replaced when the live document holds one.
            SolidsReachPopulation: (!solids.IsEmpty && ((m_solids is not null) || RequiresSolidField(definition: candidate)))
        );
    }

    // What the envelope's last fit read, as long as the measurers that fit consulted are the ones registered now: a
    // measurer registered since reads parts the fit never saw, so the next install fits again.
    private WorldDocumentInputs EnvelopeInputs =>
        (((m_envelopeInputs is { } fitted) && (m_envelopeRevision == Host.Envelope.Revision)) ? fitted : WorldDocumentInputs.All);

    // The solid field's inputs: what deciding whether the document needs a field reads, and what the field held was
    // built from. Derived from the field the document holds, so every door that adopts a field (a mutation, a reload,
    // an undo, a response swap, a checkpoint) keeps them without carrying them.
    private WorldDocumentInputs SolidInputsOf(WorldDefinition definition) {
        if (m_solidInputs is { } held) { return held; }
        _ = WorldDocumentReads.Record(build: () => NeedsContactOrSightField(definition: definition), inputs: out var requirement);

        var inputs = requirement | (m_solids?.BuiltFrom ?? WorldDocumentInputs.None);

        m_solidInputs = inputs;
        return inputs;
    }
    // The one door a solid field is adopted through, so its inputs are derived again from the field it holds.
    private void SetSolids(WorldSolidField? solids) {
        m_solids = solids;
        m_solidInputs = null;
    }

    // The SDF solid field serves contact, line of sight, and geometry-dependent lattice paint.
    internal static bool RequiresSolidField(WorldDefinition definition) =>
        (NeedsContactOrSightField(definition: definition) || SamplesCover(definition: definition));

    private static bool NeedsContactOrSightField(WorldDefinition definition) =>
        (WorldContactSelection.RequiresField(collision: definition.Collision) ||
         WorldTargetSelection.RequiresLineOfSight(definition: definition));

    // Only adding or removing cover's geometry reader changes the requirement. Ordinary row edits reuse the field.
    private static bool SamplesCover(WorldDefinition definition) =>
        definition.AuthoredState.Any(predicate: static row => row.Field?.Paint?.Any(predicate: static fill => fill is WorldLatticeFill.Cover) == true);

    // Builds the solid field an install's plan asks for, before install, so the warp-free evaluator's excluded-op
    // ceiling is a refusal rather than a constructor throw; a plan that keeps the field answers the live one. The
    // collision tuning alone leaves the compiled program as it is: when the live field exists and the candidate still
    // needs one, the existing evaluator is re-wrapped with the new scalars.
    private bool TryStageSolids(WorldProductPlan products, WorldDefinition candidate, out WorldSolidField? solids, out string reason) {
        solids = m_solids;
        reason = string.Empty;
        if (products.Solids.IsEmpty) { return true; }
        if (products.SolidsRetuneAlone && (m_solids is { } live) && WorldContactSelection.RequiresField(collision: candidate.Collision)) {
            solids = live.WithTuning(tuning: FixedWorldCollision.Compile(collision: candidate.Collision));
            return true;
        }
        return TryBuildSolids(definition: candidate, reason: out reason, solids: out solids, previous: m_solids);
    }
    // Runs the render envelope's fit over a candidate, recording what it read; the inputs are adopted only when the
    // candidate installs.
    private bool TryFitEnvelope(WorldDefinition candidate, out WorldDocumentInputs inputs, out string reason) {
        var recording = WorldDocumentReads.Begin();
        bool fits;

        try {
            fits = Host.Envelope.TryFit(candidate: candidate, reason: out reason);
        } finally {
            inputs = recording.End();
        }
        return fits;
    }
    // Prepares the addon host against a candidate, recording what it read.
    private static bool TryPrepareAddons(IWorldAddonHost addons, WorldDefinition? current, WorldDefinition candidate, out IWorldAddonPreparedPlan? plan, out WorldDocumentInputs inputs, out string? reason) {
        var recording = WorldDocumentReads.Begin();

        try {
            return addons.TryPrepare(candidate: candidate, current: current, plan: out plan, reason: out reason);
        } finally {
            inputs = recording.End();
        }
    }
    // Prepares the machine host against a candidate, recording what it read. `validated` says the candidate was
    // validated as the change it makes to `current` (IWorldMachineHost.TryPrepare).
    private bool TryPrepareMachines(WorldDefinition? current, WorldDefinition candidate, out IWorldMachinePreparedPlan? plan, out WorldDocumentInputs inputs, out string? reason, WorldDefinitionAdmission? admission, bool reload = false, bool validated = false) {
        var recording = WorldDocumentReads.Begin();

        try {
            return Host.Machines.TryPrepare(admission: admission, candidate: candidate, current: current, plan: out plan, reason: out reason, reload: reload, validated: validated);
        } finally {
            inputs = recording.End();
        }
    }
    // Adopts what an installed candidate's product builds read. A product the install kept keeps its inputs.
    private void AdoptProductInputs(WorldDocumentInputs? envelope, WorldDocumentInputs? addons, WorldDocumentInputs? machines) {
        if (envelope is { } fitted) {
            m_envelopeInputs = fitted;
            m_envelopeRevision = Host.Envelope.Revision;
        }
        if (addons is { } prepared) { m_addonInputs = prepared; }
        if (machines is { } machine) { m_machineInputs = machine; }
    }

    /// <summary>Records what the machine host's boot preparation read, so the first install judges the machines by
    /// it.</summary>
    /// <param name="inputs">What the boot preparation read.</param>
    internal void AdoptBootMachineInputs(WorldDocumentInputs inputs) => m_machineInputs = inputs;

    // Narrates which products an install rebuilt, which parts of the document moved them, and how long each took
    // (microseconds; a narrow reload, which times nothing, passes none), and counts both into world.boot.
    private void NarrateProducts(WorldProductPlan plan, bool population, InstallTimings? timings = null) {
        WorldBootWork.Count(kind: WorldBootWork.ProductPlans);
        if (!plan.Envelope.IsEmpty) { WorldBootWork.Count(kind: WorldBootWork.EnvelopeFits); }
        if (!plan.Solids.IsEmpty) { WorldBootWork.Count(kind: WorldBootWork.SolidBuilds); }
        if (!plan.Addons.IsEmpty) { WorldBootWork.Count(kind: WorldBootWork.AddonPrepares); }
        if (!plan.Machines.IsEmpty) { WorldBootWork.Count(kind: WorldBootWork.MachinePrepares); }
        if (population) { WorldBootWork.Count(kind: WorldBootWork.PopulationRebuilds); }

        var took = string.Empty;

        if (timings is { } spent) {
            WorldBootWork.Count(amount: spent.Envelope, kind: WorldBootWork.EnvelopeMicroseconds);
            WorldBootWork.Count(amount: spent.Solids, kind: WorldBootWork.SolidMicroseconds);
            WorldBootWork.Count(amount: spent.Addons, kind: WorldBootWork.AddonMicroseconds);
            WorldBootWork.Count(amount: spent.Machines, kind: WorldBootWork.MachineMicroseconds);
            WorldBootWork.Count(amount: spent.Install, kind: WorldBootWork.InstallMicroseconds);
            took = string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"; took us envelope {spent.Envelope} solids {spent.Solids} addons {spent.Addons} machines {spent.Machines} install {spent.Install}");
        }
        if (Host.Output.HasNarrationSink) {
            Host.Output.Narrate(channel: "world.products", text: $"[world.products] changed {plan.Changed}; {plan.Describe(population: population)}{took}");
        }
    }
}

/// <summary>Which compiled products an install rebuilds (<see cref="WorldDocument.PlanProducts"/>), each named by the
/// parts of the document that moved it: empty for a product the install keeps.</summary>
/// <param name="Changed">The parts the candidate changed.</param>
/// <param name="Envelope">The changed parts the render envelope's last fit read.</param>
/// <param name="Solids">The changed parts the solid field was built from.</param>
/// <param name="Addons">The changed parts the addon host's last preparation read.</param>
/// <param name="Machines">The changed parts the machine host's last preparation read.</param>
/// <param name="Population">The changed parts the population was built from.</param>
/// <param name="Input">The changed parts the input runtime and its owners were built from
/// (<see cref="WorldInputRuntime.BuiltFrom"/>).</param>
/// <param name="SolidsReachPopulation">Whether rebuilding the solid field hands the population a new field.</param>
internal readonly record struct WorldProductPlan(
    WorldDocumentInputs Changed,
    WorldDocumentInputs Envelope,
    WorldDocumentInputs Solids,
    WorldDocumentInputs Addons,
    WorldDocumentInputs Machines,
    WorldDocumentInputs Population,
    WorldDocumentInputs Input,
    bool SolidsReachPopulation
) {
    /// <summary>Gets whether the population rebuilds: a part it was built from changed, or it receives a new solid
    /// field.</summary>
    public bool RebuildsPopulation => (!Population.IsEmpty || SolidsReachPopulation);
    /// <summary>Gets whether the input runtime reconfigures its owners: a part they were built from changed, or the
    /// population rebuilt the bodies and the input catalog they read.</summary>
    public bool ReconfiguresInput => (!Input.IsEmpty || RebuildsPopulation);
    /// <summary>Gets whether the solid field's only changed input is the collision tuning, which leaves its compiled
    /// program as it is.</summary>
    public bool SolidsRetuneAlone => (Solids == WorldDocumentInputs.Of(WorldDocumentInput.Collision));

    /// <summary>Returns this plan for a presentation install, which changes only what shading reads and keeps every
    /// product but the render envelope's fit (<see cref="WorldDocument.InstallKindOf"/>).</summary>
    /// <returns>The plan with only its envelope fit.</returns>
    public WorldProductPlan ForField() => this with {
        Population = WorldDocumentInputs.None,
        Input = WorldDocumentInputs.None,
        SolidsReachPopulation = false,
    };

    public WorldProductPlan ForPresentation() => (this with {
        Addons = WorldDocumentInputs.None,
        Input = WorldDocumentInputs.None,
        Machines = WorldDocumentInputs.None,
        Population = WorldDocumentInputs.None,
        Solids = WorldDocumentInputs.None,
        SolidsReachPopulation = false,
    });
    /// <summary>Returns the products the plan rebuilds and what moved each, then those it keeps.</summary>
    /// <param name="population">Whether the population rebuilt.</param>
    /// <returns>The description.</returns>
    public string Describe(bool population) {
        var rebuilt = new List<string>();
        var kept = new List<string>();

        Add(name: "envelope", parts: Envelope);
        Add(name: "solids", parts: Solids);
        Add(name: "addons", parts: Addons);
        Add(name: "machines", parts: Machines);
        if (population) { rebuilt.Add(item: (Population.IsEmpty ? "population (new solid field)" : $"population ({Population})")); } else { kept.Add(item: "population"); }
        if (!Input.IsEmpty) { rebuilt.Add(item: $"input ({Input})"); } else if (population) { rebuilt.Add(item: "input (rebuilt population)"); } else { kept.Add(item: "input"); }
        return $"rebuilt {((rebuilt.Count == 0) ? "nothing" : string.Join(separator: ", ", values: rebuilt))}; kept {((kept.Count == 0) ? "nothing" : string.Join(separator: ", ", values: kept))}";

        void Add(string name, WorldDocumentInputs parts) {
            if (parts.IsEmpty) { kept.Add(item: name); } else { rebuilt.Add(item: $"{name} ({parts})"); }
        }
    }
}
