namespace Puck.Physics;

/// <summary>
/// The independent islands of one rigid step: the step's bodies split by the manifolds that join them, each island the
/// bodies one chain of manifolds through dynamic bodies connects and every manifold among them. A static side joins
/// nothing (it is only read), so a pile resting on one floor is one island and two piles on it are two. Two islands
/// share no dynamic body, so <see cref="FixedRigidWorld.SolveIsland"/> solves each one alone, on any thread, to the
/// bits one <see cref="FixedRigidWorld.Step"/> over every body and manifold leaves.
/// </summary>
/// <remarks>
/// <para><b>Order.</b> The partition is a function of the step's manifold sides alone. Islands are numbered by their
/// lowest body; an island's bodies are in ascending body order and its manifolds in ascending manifold order, which is
/// the order the whole step lists them in, filtered to the island, so a manifold's place among its island's manifolds
/// is its place in the whole step's sweep. A body no manifold joins is an island of its own. The manifolds neither of
/// whose sides is a dynamic body of the step write nothing but themselves, and form one trailing island holding no
/// body.</para>
/// <para>Retained between builds: a warm build allocates nothing.</para>
/// </remarks>
public sealed class FixedRigidIslands {
    // Each body's union-find parent; a root is the lowest body of its set.
    private int[] m_parent = [];
    // Each root body's island, then each body's and each manifold's while the orders are laid out.
    private int[] m_island = [];
    private int[] m_manifoldIsland = [];
    private int[] m_bodyOrder = [];
    private int[] m_manifoldOrder = [];
    // Island i holds bodies [m_bodyStarts[i], m_bodyStarts[i + 1]) of the body order, and likewise its manifolds.
    private int[] m_bodyStarts = new int[1];
    private int[] m_manifoldStarts = new int[1];
    private int m_bodies;
    private int m_manifolds;

    /// <summary>Gets the number of islands the latest build made.</summary>
    public int Count { get; private set; }
    /// <summary>Gets the step's bodies, island by island, each island's in ascending order.</summary>
    public ReadOnlySpan<int> BodyOrder => m_bodyOrder.AsSpan(start: 0, length: m_bodies);
    /// <summary>Gets the step's manifolds, island by island, each island's in ascending order.</summary>
    public ReadOnlySpan<int> ManifoldOrder => m_manifoldOrder.AsSpan(start: 0, length: m_manifolds);

    /// <summary>Returns where an island's bodies start in <see cref="BodyOrder"/>.</summary>
    /// <param name="island">The island.</param>
    /// <returns>The island's first place in the body order.</returns>
    public int BodyStart(int island) => m_bodyStarts[island];
    /// <summary>Returns one past where an island's bodies end in <see cref="BodyOrder"/>.</summary>
    /// <param name="island">The island.</param>
    /// <returns>The place after the island's last body.</returns>
    public int BodyEnd(int island) => m_bodyStarts[(island + 1)];
    /// <summary>Returns where an island's manifolds start in <see cref="ManifoldOrder"/>.</summary>
    /// <param name="island">The island.</param>
    /// <returns>The island's first place in the manifold order.</returns>
    public int ManifoldStart(int island) => m_manifoldStarts[island];
    /// <summary>Returns one past where an island's manifolds end in <see cref="ManifoldOrder"/>.</summary>
    /// <param name="island">The island.</param>
    /// <returns>The place after the island's last manifold.</returns>
    public int ManifoldEnd(int island) => m_manifoldStarts[(island + 1)];

    /// <summary>Splits a step into its islands.</summary>
    /// <param name="bodies">The number of bodies the step integrates, listed in its order as ordinals from zero.</param>
    /// <param name="sideA">Each manifold's A side, in the step's manifold order: the side's body ordinal when it is a
    /// dynamic body of the step, or -1 for a static side.</param>
    /// <param name="sideB">Each manifold's B side, likewise.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bodies"/> is negative, or a side names no body of
    /// the step.</exception>
    /// <exception cref="ArgumentException">The two sides' lengths differ.</exception>
    public void Build(int bodies, ReadOnlySpan<int> sideA, ReadOnlySpan<int> sideB) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: bodies);
        if (sideA.Length != sideB.Length) {
            throw new ArgumentException(message: "every manifold names both of its sides.", paramName: nameof(sideB));
        }

        var manifolds = sideA.Length;

        Size(bodies: bodies, manifolds: manifolds);
        for (var body = 0; (body < bodies); body++) { m_parent[body] = body; }
        for (var manifold = 0; (manifold < manifolds); manifold++) {
            var a = sideA[manifold];
            var b = sideB[manifold];

            ArgumentOutOfRangeException.ThrowIfLessThan(value: a, other: -1, paramName: nameof(sideA));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: a, other: bodies, paramName: nameof(sideA));
            ArgumentOutOfRangeException.ThrowIfLessThan(value: b, other: -1, paramName: nameof(sideB));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: b, other: bodies, paramName: nameof(sideB));
            if ((a >= 0) && (b >= 0)) { Union(left: a, right: b); }
        }

        // A root is the lowest body of its island, so numbering the roots in ascending order numbers the islands by
        // their lowest body.
        var islands = 0;

        for (var body = 0; (body < bodies); body++) {
            if (Find(body: body) == body) { m_island[body] = islands++; }
        }
        for (var body = 0; (body < bodies); body++) { m_island[body] = m_island[Find(body: body)]; }

        // The manifolds that join no dynamic body form one trailing island.
        var loose = false;

        for (var manifold = 0; (manifold < manifolds); manifold++) {
            var side = ((sideA[manifold] >= 0) ? sideA[manifold] : sideB[manifold]);

            if (side >= 0) {
                m_manifoldIsland[manifold] = m_island[side];
            } else {
                m_manifoldIsland[manifold] = islands;
                loose = true;
            }
        }
        if (loose) { islands++; }
        Lay(bodies: bodies, islands: islands, manifolds: manifolds);
    }
    /// <summary>Holds every body and manifold in one island, in the step's order: the whole step solved as one
    /// sweep.</summary>
    /// <param name="bodies">The number of bodies the step integrates.</param>
    /// <param name="manifolds">The number of manifolds it solves.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bodies"/> or <paramref name="manifolds"/> is
    /// negative.</exception>
    public void Whole(int bodies, int manifolds) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: bodies);
        ArgumentOutOfRangeException.ThrowIfNegative(value: manifolds);
        Size(bodies: bodies, manifolds: manifolds);
        m_island.AsSpan(start: 0, length: bodies).Clear();
        m_manifoldIsland.AsSpan(start: 0, length: manifolds).Clear();
        Lay(bodies: bodies, islands: (((bodies + manifolds) > 0) ? 1 : 0), manifolds: manifolds);
    }

    // Grows the retained arrays to hold a step.
    private void Size(int bodies, int manifolds) {
        if (m_parent.Length < bodies) {
            m_parent = new int[bodies];
            m_island = new int[bodies];
            m_bodyOrder = new int[bodies];
        }
        if (m_manifoldIsland.Length < manifolds) {
            m_manifoldIsland = new int[manifolds];
            m_manifoldOrder = new int[manifolds];
        }
        m_bodies = bodies;
        m_manifolds = manifolds;
    }
    // Lays the bodies and manifolds out island by island: a counting sort by island, stable, so each island keeps the
    // step's order.
    private void Lay(int bodies, int islands, int manifolds) {
        if (m_bodyStarts.Length < (islands + 1)) {
            m_bodyStarts = new int[(islands + 1)];
            m_manifoldStarts = new int[(islands + 1)];
        }
        Count = islands;
        CountingSort(island: m_island.AsSpan(start: 0, length: bodies), islands: islands, order: m_bodyOrder, starts: m_bodyStarts);
        CountingSort(island: m_manifoldIsland.AsSpan(start: 0, length: manifolds), islands: islands, order: m_manifoldOrder, starts: m_manifoldStarts);
    }
    // Writes each item's place in island order, and each island's start; the items of one island keep their order.
    private static void CountingSort(ReadOnlySpan<int> island, int islands, int[] order, int[] starts) {
        starts.AsSpan(start: 0, length: (islands + 1)).Clear();
        foreach (var held in island) { starts[(held + 1)]++; }
        for (var at = 0; (at < islands); at++) { starts[(at + 1)] += starts[at]; }

        // The next free place of each island is its start plus the items already placed, which the start of the island
        // after it holds until the last pass restores it.
        for (var item = 0; (item < island.Length); item++) { order[starts[island[item]]++] = item; }
        for (var at = islands; (at > 0); at--) { starts[at] = starts[(at - 1)]; }
        starts[0] = 0;
    }
    // The root of a body's set, halving the path on the way.
    private int Find(int body) {
        while (m_parent[body] != body) {
            m_parent[body] = m_parent[m_parent[body]];
            body = m_parent[body];
        }
        return body;
    }
    // Joins two bodies' sets under the lower root.
    private void Union(int left, int right) {
        var leftRoot = Find(body: left);
        var rightRoot = Find(body: right);

        if (leftRoot < rightRoot) {
            m_parent[rightRoot] = leftRoot;
        } else if (rightRoot < leftRoot) {
            m_parent[leftRoot] = rightRoot;
        }
    }
}
