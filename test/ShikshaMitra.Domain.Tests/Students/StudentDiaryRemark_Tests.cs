using System;
using ShikshaMitra.Students.StudentDiary;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Domain.Tests.Students;

public class StudentDiaryRemark_Tests
{
	[Fact]
	public void Reply_should_also_acknowledge_the_remark()
	{
		var remark = CreateRemark();
		var parent = Guid.NewGuid();
		var now = new DateTime(2026, 12, 12, 10, 30, 0, DateTimeKind.Utc);

		remark.AddParentComment(parent, "We will follow up at home.", now);

		remark.IsAcknowledged.ShouldBeTrue();
		remark.AcknowledgedByUserId.ShouldBe(parent);
		remark.AcknowledgedAt.ShouldBe(now);
		remark.ParentCommentByUserId.ShouldBe(parent);
		Should.Throw<BusinessException>(() => remark.EditStructured(new DateOnly(2026, 12, 11), Guid.NewGuid(), "Uniform", "Title", "Updated", null, null));
	}

	[Fact]
	public void Draft_should_be_published_without_a_guardian_recipient()
	{
		var remark = new StudentDiaryRemark(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null,
			new DateOnly(2026, 12, 11), Guid.NewGuid(), "Uniform", "Bring uniform", "The uniform was incomplete.", "Please check the uniform before school.", false, null);

		remark.IsSent.ShouldBeFalse();
		remark.NextStep.ShouldBe("Please check the uniform before school.");
		remark.PublishToStudentFamily();
		remark.IsSent.ShouldBeTrue();
		remark.RecipientUserId.ShouldBeNull();
		Should.Throw<BusinessException>(() => remark.PublishToStudentFamily());
	}

	[Fact]
	public void Category_should_accept_a_short_name_within_the_maximum_length()
	{
		var category = new StudentDiaryRemarkCategory(Guid.NewGuid(), Guid.NewGuid(), "Uniform", 0);

		category.Name.ShouldBe("Uniform");
	}

	private static StudentDiaryRemark CreateRemark() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null,
		new DateOnly(2026, 12, 11), Guid.NewGuid(), "Uniform", "Bring uniform", "The uniform was incomplete.", null, true, Guid.NewGuid());
}
