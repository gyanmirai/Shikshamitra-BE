using System;
using ShikshaMitra.Academic.Timetable.Substitutions;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Academic.Timetable;

public class SubstitutionRequest_Tests
{
    [Theory]
    [InlineData(SubstitutionStatus.Completed)]
    [InlineData(SubstitutionStatus.Cancelled)]
    public void Closed_duty_cannot_be_reassigned_or_reopened(SubstitutionStatus status)
    {
        var duty = new SubstitutionRequest(Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 9, 1),
            "Period 1", new TimeOnly(9, 0), new TimeOnly(9, 45), "Class 6", "A", "Science",
            "Class teacher", "Room 1", "Teacher absent", SubstitutionPriority.Normal,
            SubstitutionSource.Manual, acknowledgementRequired: true);
        var teacherId = Guid.NewGuid();
        duty.Assign(teacherId, "Substitute", null, null, null, "Low", SubstitutionConflictStatus.Clear, null, false);
        duty.Acknowledge("Accepted");

        if (status == SubstitutionStatus.Completed)
        {
            duty.Complete();
            Should.Throw<BusinessException>(() => duty.Cancel("Late cancellation"));
        }
        else
        {
            duty.Cancel("Original reason");
            duty.Cancel("Retried with another reason");
            duty.ConflictReason.ShouldBe("Original reason");
        }

        Should.Throw<BusinessException>(() => duty.Assign(Guid.NewGuid(), "Another teacher", null,
            null, null, "Low", SubstitutionConflictStatus.Clear, null, false));
        Should.Throw<BusinessException>(() => duty.Acknowledge(null));
        Should.Throw<BusinessException>(() => duty.RequestChange("Change"));
        Should.Throw<BusinessException>(() => duty.Reject("Reject"));
        duty.Status.ShouldBe(status);
        duty.SubstituteTeacherId.ShouldBe(teacherId);
    }
}
