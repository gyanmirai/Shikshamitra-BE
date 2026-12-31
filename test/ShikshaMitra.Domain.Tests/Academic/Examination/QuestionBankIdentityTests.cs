using System;
using ShikshaMitra.Academic.QuestionBank;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.Examination;

public class QuestionBankIdentityTests
{
    [Fact]
    public void New_questions_keep_their_supplied_ids_before_persistence()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var year = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        QuestionBankItem Create(Guid id) => new(id, tenant, year, Guid.NewGuid(), Guid.NewGuid(),
            "Practice", QuestionType.ShortAnswer, QuestionBank.DifficultyLevel.Easy, 5,
            Guid.NewGuid(), QuestionVisibility.Department);

        Create(first).Id.ShouldBe(first);
        Create(second).Id.ShouldBe(second);
    }
}
