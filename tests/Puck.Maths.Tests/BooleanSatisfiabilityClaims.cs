namespace Puck.Maths.Tests;

/// <summary>Claims over <see cref="BooleanSatisfiability"/>: every answer on small seeded formulas against an exhaustive
/// truth table, a pigeonhole proof, clauses added between solves, and the conflict budget.</summary>
internal static class BooleanSatisfiabilityClaims {
    public static string? VsTruthTable() {
        var random = new Random(Seed: 2261);

        for (var trial = 0; (trial < 3000); trial++) {
            var variables = (1 + random.Next(maxValue: 14));
            var clauses = new List<int[]>();

            for (var count = random.Next(maxValue: (variables * 6)); (count > 0); count--) {
                var clause = new int[(1 + random.Next(maxValue: (1 + random.Next(maxValue: 4))))];

                for (var at = 0; (at < clause.Length); at++) {
                    clause[at] = ((1 + random.Next(maxValue: variables)) * ((random.Next(maxValue: 2) == 0) ? 1 : -1));
                }

                clauses.Add(item: clause);
            }

            // Half the trials add their clauses in two batches with a solve between, which must not change the answer.
            var formula = new BooleanSatisfiability();
            var split = (((trial % 2) == 0) ? clauses.Count : random.Next(maxValue: (clauses.Count + 1)));

            for (var variable = 0; (variable < variables); variable++) {
                _ = formula.AddVariable();
            }

            for (var at = 0; (at < split); at++) {
                formula.AddClause(literals: clauses[at]);
            }

            if (split < clauses.Count) {
                var early = formula.Solve(conflictBudget: 1_000_000L);

                if ((early == SatisfiabilityResult.Satisfiable) != Satisfiable(clauses: clauses.GetRange(index: 0, count: split), variables: variables)) {
                    return $"trial {trial}: the first {split} clauses answer {early}";
                }

                for (var at = split; (at < clauses.Count); at++) {
                    formula.AddClause(literals: clauses[at]);
                }
            }

            var answer = formula.Solve(conflictBudget: 1_000_000L);
            var truth = Satisfiable(clauses: clauses, variables: variables);

            if (answer == SatisfiabilityResult.Unknown) {
                return $"trial {trial}: {variables} variables answer Unknown within a million conflicts";
            }

            if ((answer == SatisfiabilityResult.Satisfiable) != truth) {
                return $"trial {trial}: answers {answer}, the truth table {(truth ? "satisfiable" : "unsatisfiable")}";
            }

            if (answer != SatisfiabilityResult.Satisfiable) {
                continue;
            }

            if (!clauses.All(predicate: clause => clause.Any(predicate: literal => (formula.Value(variable: Math.Abs(value: literal)) == (literal > 0))))) {
                return $"trial {trial}: the assignment found leaves a clause false";
            }

            var again = new BooleanSatisfiability();

            for (var variable = 0; (variable < variables); variable++) {
                _ = again.AddVariable();
            }

            foreach (var clause in clauses) {
                again.AddClause(literals: clause);
            }

            _ = again.Solve(conflictBudget: 1_000_000L);

            if ((split == clauses.Count) && Enumerable.Range(start: 1, count: variables).Any(predicate: variable => (again.Value(variable: variable) != formula.Value(variable: variable)))) {
                return $"trial {trial}: a second solver given the same clauses finds another assignment";
            }
        }

        // Random 3-SAT at the threshold (about 4.26 clauses a variable), where about half are satisfiable and the
        // answer takes search: the floor keeps the trials hard enough that conflicts, learning and backjumps decide them.
        var hard = 0L;

        for (var trial = 0; (trial < 600); trial++) {
            var variables = (10 + random.Next(maxValue: 7));
            var clauses = new List<int[]>();

            for (var count = ((variables * 426) / 100); (count > 0); count--) {
                var clause = new int[3];

                for (var at = 0; (at < 3); at++) {
                    int variable;

                    do {
                        variable = (1 + random.Next(maxValue: variables));
                    } while (clause.AsSpan(start: 0, length: at).Contains(value: variable) || clause.AsSpan(start: 0, length: at).Contains(value: -variable));

                    clause[at] = (variable * ((random.Next(maxValue: 2) == 0) ? 1 : -1));
                }

                clauses.Add(item: clause);
            }

            var formula = new BooleanSatisfiability();

            for (var variable = 0; (variable < variables); variable++) {
                _ = formula.AddVariable();
            }

            foreach (var clause in clauses) {
                formula.AddClause(literals: clause);
            }

            var answer = formula.Solve(conflictBudget: 1_000_000L);

            hard += formula.Conflicts;

            if ((answer == SatisfiabilityResult.Satisfiable) != Satisfiable(clauses: clauses, variables: variables)) {
                return $"threshold trial {trial}: {variables} variables answer {answer} against the truth table";
            }

            if ((answer == SatisfiabilityResult.Satisfiable) && !clauses.All(predicate: clause => clause.Any(predicate: literal => (formula.Value(variable: Math.Abs(value: literal)) == (literal > 0))))) {
                return $"threshold trial {trial}: the assignment found leaves a clause false";
            }
        }

        if (hard < 2400L) {
            return $"the threshold trials meet only {hard} conflicts";
        }

        // Eight pigeons in seven holes: unsatisfiable, and hard enough that learnt clauses are reduced on the way.
        var pigeons = Pigeonhole(pigeons: 8, holes: 7);

        if (pigeons.Solve(conflictBudget: 10_000_000L) != SatisfiabilityResult.Unsatisfiable) {
            return "eight pigeons fit seven holes";
        }

        // The first reduction waits for 2000 learnt clauses, each from a conflict, so fewer conflicts never reach it.
        if (pigeons.Conflicts < 3000L) {
            return $"eight pigeons in seven holes take only {pigeons.Conflicts} conflicts, short of a reduction";
        }

        var budgeted = Pigeonhole(pigeons: 8, holes: 7);

        if (budgeted.Solve(conflictBudget: 10L) != SatisfiabilityResult.Unknown) {
            return "ten conflicts settle eight pigeons in seven holes";
        }

        if (budgeted.Conflicts != 11L) {
            return $"a budget of ten conflicts stops after {budgeted.Conflicts}, not at the eleventh";
        }

        if (Pigeonhole(pigeons: 7, holes: 7).Solve(conflictBudget: 10_000_000L) != SatisfiabilityResult.Satisfiable) {
            return "seven pigeons do not fit seven holes";
        }

        var empty = new BooleanSatisfiability();

        if (empty.Solve(conflictBudget: 0L) != SatisfiabilityResult.Satisfiable) { return "the empty formula is not satisfiable"; }

        empty.AddClause(literals: []);

        if (empty.Solve(conflictBudget: 0L) != SatisfiabilityResult.Unsatisfiable) { return "the empty clause is satisfiable"; }

        var one = new BooleanSatisfiability();

        _ = one.AddVariable();

        if (!Throws<ArgumentOutOfRangeException>(action: () => one.AddClause(literals: [0]))) { return "literal 0 is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => one.AddClause(literals: [2]))) { return "a literal past the variables is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => one.AddClause(literals: [-2]))) { return "a negated literal past the variables is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => one.Value(variable: 0))) { return "variable 0 is read"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => one.Value(variable: 2))) { return "a variable past the variables is read"; }

        return null;
    }

    private static BooleanSatisfiability Pigeonhole(int pigeons, int holes) {
        var formula = new BooleanSatisfiability();
        var sits = new int[pigeons, holes];

        for (var pigeon = 0; (pigeon < pigeons); pigeon++) {
            for (var hole = 0; (hole < holes); hole++) {
                sits[pigeon, hole] = formula.AddVariable();
            }
        }

        for (var pigeon = 0; (pigeon < pigeons); pigeon++) {
            var some = new int[holes];

            for (var hole = 0; (hole < holes); hole++) {
                some[hole] = sits[pigeon, hole];
            }

            formula.AddClause(literals: some);
        }

        for (var hole = 0; (hole < holes); hole++) {
            for (var pigeon = 0; (pigeon < pigeons); pigeon++) {
                for (var other = (pigeon + 1); (other < pigeons); other++) {
                    formula.AddClause(literals: [-sits[pigeon, hole], -sits[other, hole]]);
                }
            }
        }

        return formula;
    }
    // Every assignment in turn, each clause read as the bits its positive and its negative literals need.
    private static bool Satisfiable(List<int[]> clauses, int variables) {
        var positive = new int[clauses.Count];
        var negative = new int[clauses.Count];

        for (var at = 0; (at < clauses.Count); at++) {
            foreach (var literal in clauses[at]) {
                if (literal > 0) { positive[at] |= (1 << (literal - 1)); } else { negative[at] |= (1 << (-literal - 1)); }
            }
        }

        for (var assignment = 0; (assignment < (1 << variables)); assignment++) {
            var all = true;

            for (var at = 0; (all && (at < clauses.Count)); at++) {
                all = (((positive[at] & assignment) | (negative[at] & ~assignment)) != 0);
            }

            if (all) {
                return true;
            }
        }

        return false;
    }
}
