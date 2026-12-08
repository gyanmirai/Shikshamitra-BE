using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Records;

public class StudentRecordReportPopulation(StudentDirectoryQueryService directory) : ITransientDependency
{
	internal async Task<IQueryable<StudentEnrollment>> GetActiveAsync(StudentRecordReportInput input) =>
		(await GetActivePlacementsAsync(input)).Select(placement => placement.Enrollment);

	internal async Task<IQueryable<ActivePlacement>> GetActivePlacementsAsync(StudentRecordReportInput input)
	{
		if (!input.AcademicYearId.HasValue || input.AcademicYearId == Guid.Empty || input.StudentId.HasValue || input.Status != null ||
			input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100 ||
			new[] { input.BoardId, input.MediumId, input.StandardId, input.DivisionId }.Any(id => id == Guid.Empty))
			throw new BusinessException("Students:Records:InvalidReport");

		var students = await directory.GetPopulationAsync(new() { Population = "Active" });
		var enrollments = await directory.GetScopedActiveEnrollmentsAsync(new()
		{
			AcademicYearId = input.AcademicYearId,
			BoardId = input.BoardId,
			MediumId = input.MediumId,
			StandardId = input.StandardId,
			DivisionId = input.DivisionId
		});
		return from enrollment in enrollments
			join student in students on enrollment.StudentId equals student.Id
			select new ActivePlacement { Enrollment = enrollment, Student = student };
	}

	internal sealed class ActivePlacement
	{
		public required StudentEnrollment Enrollment { get; init; }
		public required Student Student { get; init; }
	}
}
