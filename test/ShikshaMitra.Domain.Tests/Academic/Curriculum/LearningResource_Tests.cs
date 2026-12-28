using System;
using ShikshaMitra.Academic.Syllabus;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Academic.Curriculum;

public class LearningResource_Tests
{
	[Fact]
	public void Update_Should_Persist_New_Syllabus_Target_And_Respect_Published_Lock()
	{
		var resource = new LearningResource(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
			Guid.NewGuid(), Guid.NewGuid(), "Worksheet", null, "Document", "worksheet.pdf", "worksheet.pdf",
			"application/pdf", 100, LearningResourceVisibility.Students);
		var standardId = Guid.NewGuid();
		var subjectId = Guid.NewGuid();
		var chapterId = Guid.NewGuid();
		resource.Update(standardId, subjectId, chapterId, null, resource.Title, resource.Topic, resource.ResourceType,
			resource.BlobName, resource.FileName, resource.ContentType, resource.Size, resource.Visibility);
		resource.StandardId.ShouldBe(standardId);
		resource.SubjectId.ShouldBe(subjectId);
		resource.ChapterId.ShouldBe(chapterId);
		resource.DivisionId.ShouldBeNull();

		Should.Throw<BusinessException>(() => resource.Publish(null, null));
		resource.Submit(Guid.NewGuid());
		resource.Publish(Guid.NewGuid(), null);
		Should.Throw<BusinessException>(() => resource.Update(Guid.NewGuid(), subjectId, chapterId, null,
			resource.Title, resource.Topic, resource.ResourceType, resource.BlobName, resource.FileName,
			resource.ContentType, resource.Size, resource.Visibility));
		resource.StandardId.ShouldBe(standardId);
	}
}
