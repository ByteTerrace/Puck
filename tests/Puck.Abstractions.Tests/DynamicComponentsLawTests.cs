using Puck.Abstractions.Collections;

namespace Puck.Abstractions.Tests;

/// <summary>Laws of <see cref="DynamicComponents"/>: after any batch of element, edge and amount changes, its labels,
/// totals and member counts equal the components of the same graph recomputed from nothing, whichever repair answered
/// each cut.</summary>
public sealed class DynamicComponentsLawTests {
    // Seeds chosen to cover small and large components: the probed single cut needs one of at least 32 members.
    [Theory]
    [InlineData(1, 24, 40, 2)]
    [InlineData(7, 96, 160, 1)]
    [InlineData(31, 160, 96, 3)]
    public void LabelsAndTotalsEqualAFreshGroupingAfterEveryBatch(int seed, int elements, int edges, int amounts) {
        var random = new Random(Seed: seed);
        var graph = new DynamicComponents(amounts: amounts, edges: edges, elements: elements);
        var present = new bool[elements];
        var ends = new (int First, int Second)?[edges];
        var amount = new long[elements, amounts];

        for (var batch = 0; (batch < 400); batch++) {
            var steps = random.Next(maxValue: 12, minValue: 1);

            for (var step = 0; (step < steps); step++) {
                var element = random.Next(maxValue: elements);
                var edge = random.Next(maxValue: edges);

                switch (random.Next(maxValue: 10)) {
                    case 0 or 1 when !present[element]:
                        graph.AddElement(element: element, key: (1000L - element));
                        present[element] = true;
                        for (var index = 0; (index < amounts); index++) { amount[element, index] = 0L; }
                        break;
                    case 2 when (present[element] && !Touches(element: element, ends: ends)):
                        graph.RemoveElement(element: element);
                        present[element] = false;
                        break;
                    case 3 or 4 or 5 when (ends[edge] is null): {
                            var first = random.Next(maxValue: elements);
                            var second = ((random.Next(maxValue: 8) == 0) ? first : random.Next(maxValue: elements));

                            if (!present[first] || !present[second]) { break; }
                            graph.AddEdge(edge: edge, first: first, second: second);
                            ends[edge] = (first, second);
                            break;
                        }
                    case 6 or 7 when (ends[edge] is not null):
                        graph.RemoveEdge(edge: edge);
                        ends[edge] = null;
                        break;
                    case 8 or 9 when (present[element] && (amounts > 0)): {
                            var index = random.Next(maxValue: amounts);
                            var value = random.Next(maxValue: 51, minValue: -50);

                            graph.SetAmount(amount: index, element: element, value: value);
                            amount[element, index] = value;
                            break;
                        }
                }
            }
            Check(amount: amount, amounts: amounts, ends: ends, graph: graph, present: present);
        }
    }
    [Fact]
    public void ACutNearTheEndOfALongLineSplitsOffOrReattachesOnlyTheShortSide() {
        const int Count = 64;
        var graph = new DynamicComponents(amounts: 1, edges: (Count + 2), elements: Count);
        var present = Enumerable.Repeat(count: Count, element: true).ToArray();
        var ends = new (int First, int Second)?[(Count + 2)];
        var amount = new long[Count, 1];

        for (var element = 0; (element < Count); element++) {
            graph.AddElement(element: element, key: element);
            graph.SetAmount(amount: 0, element: element, value: 1L);
            amount[element, 0] = 1L;
        }
        for (var edge = 0; (edge < (Count - 1)); edge++) {
            graph.AddEdge(edge: edge, first: edge, second: (edge + 1));
            ends[edge] = (edge, (edge + 1));
        }
        // No other edge leaves the short side: it splits off, labelled by its own least element.
        graph.RemoveEdge(edge: 61);
        ends[61] = null;
        Check(amount: amount, amounts: 1, ends: ends, graph: graph, present: present);
        Assert.Equal(expected: 62, actual: graph.LabelOf(element: 63));
        // A chord across the next cut reattaches the short side in its place.
        graph.AddEdge(edge: (Count - 1), first: 55, second: 60);
        ends[(Count - 1)] = (55, 60);
        graph.RemoveEdge(edge: 57);
        ends[57] = null;
        Check(amount: amount, amounts: 1, ends: ends, graph: graph, present: present);
        Assert.Equal(expected: 0, actual: graph.LabelOf(element: 60));
        Assert.Equal(expected: 62L, actual: graph.Total(amount: 0, element: 0));
    }
    [Fact]
    public void AJoinThatMovesTheLeastKeyMarksEveryRelabelledElement() {
        var graph = new DynamicComponents(amounts: 0, edges: 4, elements: 4);

        graph.AddElement(element: 0, key: 10L);
        graph.AddElement(element: 1, key: 11L);
        graph.AddElement(element: 2, key: 5L);
        graph.AddEdge(edge: 0, first: 0, second: 1);
        graph.ClearMarks();
        graph.AddEdge(edge: 1, first: 1, second: 2);

        Assert.Equal(expected: 2, actual: graph.LabelOf(element: 0));
        Assert.True(condition: ((graph.MarksOf(element: 0) & DynamicComponentMarks.Label) != 0));
        Assert.True(condition: ((graph.MarksOf(element: 1) & DynamicComponentMarks.Label) != 0));
        Assert.True(condition: ((graph.MarksOf(element: 0) & DynamicComponentMarks.Component) != 0));
        Assert.True(condition: ((graph.MarksOf(element: 2) & DynamicComponentMarks.Component) != 0));
    }

    private static bool Touches((int First, int Second)?[] ends, int element) =>
        ends.Any(predicate: end => ((end is { } pair) && ((pair.First == element) || (pair.Second == element))));
    private static void Check(DynamicComponents graph, bool[] present, (int First, int Second)?[] ends, long[,] amount, int amounts) {
        var elements = present.Length;
        var parent = Enumerable.Range(count: elements, start: 0).ToArray();

        int Find(int element) {
            while (parent[element] != element) { element = parent[element] = parent[parent[element]]; }
            return element;
        }

        foreach (var end in ends) {
            if (end is { } pair) { parent[Find(element: pair.First)] = Find(element: pair.Second); }
        }
        for (var element = 0; (element < elements); element++) {
            Assert.Equal(expected: present[element], actual: graph.Contains(element: element));
            if (!present[element]) { continue; }
            var root = Find(element: element);
            var members = Enumerable.Range(count: elements, start: 0).Where(predicate: other => (present[other] && (Find(element: other) == root))).ToArray();
            var least = members.MinBy(keySelector: other => graph.Key(element: other));

            Assert.Equal(expected: least, actual: graph.LabelOf(element: element));
            Assert.Equal(expected: members.Length, actual: graph.CountOf(element: element));
            for (var index = 0; (index < amounts); index++) {
                Assert.Equal(expected: members.Sum(selector: other => amount[other, index]), actual: graph.Total(amount: index, element: element));
            }
            var walked = new List<int>();

            for (var member = graph.FirstMember(element: element); (member != -1); member = graph.NextMember(member: member)) { walked.Add(item: member); }
            Assert.Equal(expected: members, actual: walked.Order());
        }
    }
}
