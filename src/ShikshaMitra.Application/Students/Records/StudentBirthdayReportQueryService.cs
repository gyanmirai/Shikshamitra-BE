using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentBirthdayReportQueryService(StudentBirthdayAppService birthdays) : ApplicationService, ITransientDependency
{
	public const string ReportType = "BirthdayWishList";

	internal async Task<StudentRecordReportPreviewDto> GenerateAsync(StudentRecordReportInput input)
	{
		var scope = ToRosterInput(input);
		var occurrences = await birthdays.GetReportOccurrencesAsync(scope, null);
		var result = new StudentRecordReportPreviewDto
		{
			AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
			Columns = ["Student", "Class", "Division", "Birthday"],
			ExportSubjects = []
		};
		if (occurrences == null) return result;

		result.TotalCount = await AsyncExecuter.LongCountAsync(occurrences);
		if (input.SkipCount >= result.TotalCount) return result;

		var rows = await AsyncExecuter.ToListAsync(StudentBirthdayOccurrences.InRosterOrder(occurrences)
			.Skip(input.SkipCount).Take(input.MaxResultCount));
		foreach (var row in rows)
		{
			var birthday = StudentBirthdayOccurrences.FromDateKey(row.DateKey);
			result.Rows.Add(new()
			{
				["Student"] = row.StudentName,
				["Class"] = row.StandardName,
				["Division"] = row.DivisionName,
				["Birthday"] = birthday.ToString("dd MMM", CultureInfo.InvariantCulture)
			});
			result.ExportSubjects.Add(new(row.StudentId, scope.AcademicYearId, scope.AcademicYearId, OccurrenceDate: birthday,
				StandardId: row.StandardId, DivisionId: row.DivisionId));
		}
		return result;
	}

	internal async Task<List<StudentRecordReportSubject>> GetVisibleSubjectsAsync(StudentRecordReportInput input, Guid[] studentIds)
	{
		var scope = ToRosterInput(input);
		var occurrences = await birthdays.GetReportOccurrencesAsync(scope, studentIds);
		if (occurrences == null) return [];

		var rows = await AsyncExecuter.ToListAsync(occurrences.Select(row => new { row.StudentId, row.DateKey, row.StandardId, row.DivisionId }));
		return rows.Select(row => new StudentRecordReportSubject(row.StudentId, scope.AcademicYearId, scope.AcademicYearId,
			OccurrenceDate: StudentBirthdayOccurrences.FromDateKey(row.DateKey), StandardId: row.StandardId, DivisionId: row.DivisionId)).ToList();
	}

	private static StudentBirthdayQueryDto ToRosterInput(StudentRecordReportInput input)
	{
		if (input.AcademicYearId is not { } year || input.BirthdayFrom is not { } from || input.BirthdayTo is not { } to ||
			input.StudentId.HasValue || input.Status != null || input.AgeAsOf.HasValue || input.ExitFrom.HasValue || input.ExitTo.HasValue)
			throw new BusinessException(StudentRecordsErrorCodes.InvalidBirthdayQuery);

		return new StudentBirthdayQueryDto
		{
			AcademicYearId = year,
			BoardId = input.BoardId,
			MediumId = input.MediumId,
			StandardId = input.StandardId,
			DivisionId = input.DivisionId,
			Period = "custom",
			StartDate = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
			EndDate = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
			SkipCount = input.SkipCount,
			MaxResultCount = input.MaxResultCount
		};
	}
}
