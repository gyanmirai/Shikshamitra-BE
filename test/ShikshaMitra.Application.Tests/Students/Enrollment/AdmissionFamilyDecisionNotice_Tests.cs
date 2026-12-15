using System;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Application.Tests.Students.Enrollment;

public class AdmissionFamilyDecisionNotice_Tests
{
	[Theory]
	[InlineData(AdmissionApplicationStatus.Approved, "approved")]
	[InlineData(AdmissionApplicationStatus.AdmissionFinalized, "approved")]
	[InlineData(AdmissionApplicationStatus.Rejected, "rejected")]
	[InlineData(AdmissionApplicationStatus.Waitlisted, "waitlisted")]
	[InlineData(AdmissionApplicationStatus.Draft, null)]
	[InlineData(AdmissionApplicationStatus.Withdrawn, null)]
	public void Only_saved_decisions_have_family_copy(AdmissionApplicationStatus status, string? expected)
	{
		var savedAt = new DateTime(2026, 12, 2, 7, 30, 0, DateTimeKind.Utc);
		AdmissionFamilyDecisionNotice.From(status, null).ShouldBeNull();
		var notice = AdmissionFamilyDecisionNotice.From(status, savedAt);
		if (expected == null) { notice.ShouldBeNull(); return; }
		notice.ShouldNotBeNull();
		notice.Outcome.ShouldBe(expected);
		notice.Body.ShouldContain(expected);
		notice.Body.ShouldNotContain("/student/");
		notice.Revision.ShouldStartWith(expected + ":");
	}
}
