using Puck.Formats;

namespace Puck.Laws;

/// <summary>spec/budget.md §3: what stands in memory while one plan replaces another.</summary>
public static class BudgetLaws {
    /// <summary>
    /// The running plan ticks until the switch, so its TickEnvs and inputs stand beside the next plan's. The next takes their
    /// place where it fits; where it needs more, both stand; where it needs less, the larger stays. By hand: the slice's are
    /// 32 + 60 × 61 = 3692 bytes, the zone's 40 + 60 × 503 = 30220, and each has an arena of 4096 and slots of 448.
    /// </summary>
    [Law("budget/swap")]
    public static void Swap() {
        Assert.Equal(4544UL + 4544 + 3692, Budgets.CpuNeed(Plans.Constant, [Plans.Slice], Plans.Layouts), "the slice after the slice: one set of inputs");
        Assert.Equal(4544UL + 4544 + 3692 + 30220, Budgets.CpuNeed(Plans.Ports, [Plans.Slice], Plans.Layouts), "the zone after the slice: its larger set beside the slice's");
        Assert.Equal(4544UL + 4544 + 30220, Budgets.CpuNeed(Plans.Slice, [Plans.Ports], Plans.Layouts), "the slice after the zone: inside the zone's set");
        Assert.Equal(4544UL + 4544 + 30220, Budgets.CpuNeed(Plans.Slice, [Plans.Slice, Plans.Ports], Plans.Layouts), "the dearest predecessor counts");
    }
}
