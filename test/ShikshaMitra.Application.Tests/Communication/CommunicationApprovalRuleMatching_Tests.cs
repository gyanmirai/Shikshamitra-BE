using System;
using ShikshaMitra.Application.Communication;
using Xunit;

namespace ShikshaMitra.Communication;

public class CommunicationApprovalRuleMatching_Tests
{
    [Fact]
    public void Custom_rule_requires_the_selected_priority()
    {
        var priorityId = Guid.NewGuid();
        var rule = new CommunicationApprovalRule(Guid.NewGuid(), Guid.NewGuid()) { PriorityId = priorityId };

        Assert.True(Matches(rule, CommunicationImportanceLevel.Normal, priorityId));
        Assert.False(Matches(rule, CommunicationImportanceLevel.Critical, Guid.NewGuid()));
        Assert.False(Matches(rule, CommunicationImportanceLevel.Normal));
    }

    [Fact]
    public void Built_in_rule_keeps_its_minimum_importance()
    {
        var rule = new CommunicationApprovalRule(Guid.NewGuid(), Guid.NewGuid())
        {
            PriorityId = Guid.NewGuid(),
            ImportanceLevel = CommunicationImportanceLevel.Urgent
        };

        Assert.False(Matches(rule, CommunicationImportanceLevel.Normal));
        Assert.True(Matches(rule, CommunicationImportanceLevel.Urgent));
        Assert.True(Matches(rule, CommunicationImportanceLevel.Critical, Guid.NewGuid()));
    }

    private static bool Matches(CommunicationApprovalRule rule, CommunicationImportanceLevel importance,
        Guid? priorityId = null) =>
        CommunicationAppService.ApprovalRuleMatches(rule, "Announcement", CommunicationSourceModule.Manual,
            importance, [CommunicationChannelType.InApp], 1, priorityId);
}
