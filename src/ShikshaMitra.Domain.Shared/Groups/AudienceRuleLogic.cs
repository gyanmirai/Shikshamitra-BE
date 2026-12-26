using System;
using System.Collections.Generic;

namespace ShikshaMitra.Groups;

/// <summary>Splits ordered clauses into AND groups separated by OR. The first clause has no connector.</summary>
public static class AudienceRuleLogic
{
    public static List<List<T>> SplitOrGroups<T>(IEnumerable<T> rules, Func<T, RuleConjunction> conjunction)
    {
        var groups = new List<List<T>>();
        foreach (var rule in rules)
        {
            if (groups.Count == 0 || conjunction(rule) == RuleConjunction.Or)
                groups.Add(new List<T>());

            groups[^1].Add(rule);
        }

        return groups;
    }
}
