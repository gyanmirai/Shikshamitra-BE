using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentLeftReportQueryService(StudentDirectoryQueryService directory,
	StudentRecordsEnrollmentScopeService enrollmentScope, StudentRecordsAccessService access, StudentRecordsPolicyResolver policies,
	IRepository<StudentRecordTransition, Guid> transitions, IRepository<AcademicYear, Guid> years,
	IRepository<Standard, Guid> standards, IRepository<Division, Guid> divisions) : ApplicationService, ITransientDependency
{
	internal async Task<StudentRecordReportPreviewDto> GenerateAsync(StudentRecordReportInput input)
	{
		var cohort = await GetCohortAsync(input);
		var enhanced = input.ListFilters != null;
		var result = new StudentRecordReportPreviewDto
		{
			AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
			Columns = enhanced ? ["GR Number", "Student", "Class", "Division", "Exit Type", "Exit Date", "Exit Reason"] :
				["Student", "GR number", "Board", "Medium", "Class", "Division", "Exit date"],
			TotalCount = await AsyncExecuter.LongCountAsync(cohort),
			ExportSubjects = []
		};
		if (enhanced)
		{
			var outcomes = await AsyncExecuter.ToListAsync(cohort.GroupBy(row => row.Exit.Outcome)
				.Select(group => new { Outcome = group.Key, Count = group.Count() }));
			var counts = outcomes.ToDictionary(row => row.Outcome, row => row.Count);
			result.Summary = new()
			{
				["Total Exits"] = checked((int)result.TotalCount),
				["Withdrawals"] = counts.GetValueOrDefault("Withdraw"),
				["Transfers"] = counts.GetValueOrDefault("Transfer"),
				["Graduations"] = counts.GetValueOrDefault("Graduate")
			};
		}
		if (input.SkipCount >= result.TotalCount) return result;

		var classes = (await standards.GetQueryableAsync()).Where(standard => standard.TenantId == CurrentTenant.Id &&
			standard.EducationMediumStage.TenantId == CurrentTenant.Id &&
			standard.EducationMediumStage.EducationMedium.TenantId == CurrentTenant.Id &&
			standard.EducationMediumStage.EducationMedium.EducationBoard.TenantId == CurrentTenant.Id)
			.Select(standard => new
			{
				Id = (Guid?)standard.Id,
				standard.Name,
				Medium = standard.EducationMediumStage.EducationMedium.Name,
				Board = (EducationBoardType?)standard.EducationMediumStage.EducationMedium.EducationBoard.Type
			});
		var divisionOptions = (await divisions.GetQueryableAsync()).Where(division => division.TenantId == CurrentTenant.Id);
		var page = cohort.OrderByDescending(row => row.Exit.EffectiveDate).ThenBy(row => row.Student.Id)
			.Skip(input.SkipCount).Take(input.MaxResultCount);
		var projection = from row in page
			join standard in classes on row.Enrollment.StandardId equals standard.Id into classMatches
			from standard in classMatches.DefaultIfEmpty()
			join division in divisionOptions on new { row.Enrollment.StandardId, row.Enrollment.DivisionId }
				equals new { StandardId = (Guid?)division.StandardId, DivisionId = (Guid?)division.Id } into divisionMatches
			from division in divisionMatches.DefaultIfEmpty()
			orderby row.Exit.EffectiveDate descending, row.Student.Id
			select new
			{
				StudentId = row.Student.Id, ExitId = row.Exit.Id, ProfileYearId = row.Student.AcademicYearId,
				SourceYearId = row.Enrollment.AcademicYearId, ExitDate = row.Exit.EffectiveDate,
				row.Exit.Outcome, row.Exit.Reason,
				row.Student.FirstName, row.Student.MiddleName, row.Student.LastName, row.Student.GrNumber, row.Student.GrNo,
				standard.Board, standard.Medium, Class = standard.Name, Division = division == null ? null : division.Name
			};
		var rows = await AsyncExecuter.ToListAsync(projection);
		var roles = await access.GetDatabaseRoleNamesAsync();
		var maskedYears = new HashSet<Guid?>();
		var privateTextMaskedYears = new HashSet<Guid?>();
		foreach (var yearId in rows.Select(row => row.ProfileYearId).Concat(rows.Select(row => (Guid?)row.SourceYearId))
			.Append(input.AcademicYearId).Distinct())
		{
			var policy = (await policies.ResolveAsync(yearId)).Policy;
			if (policy.IsMasked("Identity", roles)) maskedYears.Add(yearId);
			if (enhanced && StudentRecordsPolicy.SensitiveGroups.Any(group => policy.IsMasked(group, roles))) privateTextMaskedYears.Add(yearId);
		}

		foreach (var row in rows)
		{
			var masked = maskedYears.Contains(input.AcademicYearId) || maskedYears.Contains(row.SourceYearId) || maskedYears.Contains(row.ProfileYearId);
			var name = masked ? "Restricted student" : string.Join(' ', new[] { row.FirstName, row.MiddleName, row.LastName }.Where(name => !string.IsNullOrWhiteSpace(name)));
			var grNumber = masked ? null : row.GrNumber ?? row.GrNo?.ToString(CultureInfo.InvariantCulture);
			var exitDate = row.ExitDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
			if (enhanced)
			{
				var reasonMasked = privateTextMaskedYears.Contains(input.AcademicYearId) || privateTextMaskedYears.Contains(row.SourceYearId) || privateTextMaskedYears.Contains(row.ProfileYearId);
				result.Rows.Add(new()
				{
					["GR Number"] = grNumber,
					["Student"] = name,
					["Class"] = row.Class ?? "Unassigned class",
					["Division"] = row.Division ?? "Unassigned division",
					["Exit Type"] = row.Outcome switch { "Withdraw" => "Withdrawal", "Graduate" => "Graduation", _ => "Transfer" },
					["Exit Date"] = exitDate,
					["Exit Reason"] = reasonMasked ? null : row.Reason
				});
			}
			else result.Rows.Add(new()
			{
				["Student"] = name,
				["GR number"] = grNumber,
				["Board"] = row.Board is { } board ? EducationBoardNames.DisplayName(board) : "Unassigned board",
				["Medium"] = row.Medium ?? "Unassigned medium",
				["Class"] = row.Class ?? "Unassigned class",
				["Division"] = row.Division ?? "Unassigned division",
				["Exit date"] = exitDate
			});
			result.ExportSubjects.Add(new(row.StudentId, row.ExitId, row.ProfileYearId));
		}
		return result;
	}

	internal async Task<List<StudentRecordReportSubject>> GetVisibleSubjectsAsync(StudentRecordReportInput input, Guid[] studentIds)
	{
		var cohort = await GetCohortAsync(input);
		return await AsyncExecuter.ToListAsync(cohort.Where(row => Enumerable.Contains(studentIds, row.Student.Id))
			.Select(row => new StudentRecordReportSubject(row.Student.Id, row.Exit.Id, row.Student.AcademicYearId, null, null, null)));
	}

	private async Task<IQueryable<ExitPlacement>> GetCohortAsync(StudentRecordReportInput input)
	{
		if (!input.AcademicYearId.HasValue || input.AcademicYearId == Guid.Empty || input.StudentId.HasValue || input.Status != null || input.AgeAsOf.HasValue ||
			input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100 || input.ExitFrom > input.ExitTo ||
			new[] { input.BoardId, input.MediumId, input.StandardId, input.DivisionId }.Any(id => id == Guid.Empty))
			throw new BusinessException("Students:Records:InvalidReport");

		var year = await years.FindAsync(item => item.Id == input.AcademicYearId && item.TenantId == CurrentTenant.Id)
			?? throw new BusinessException("Students:Records:InvalidReport");
		var start = DateOnly.FromDateTime(year.StartDate);
		var end = DateOnly.FromDateTime(year.EndDate);
		var today = DateOnly.FromDateTime(AdmissionCycleWindowEvaluator.GetInstitutionDate(Clock.Now));
		if (input.ExitFrom is { } from && from > start) start = from;
		if (input.ExitTo is { } to && to < end) end = to;
		if (today < end) end = today;
		var firstDate = start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var lastDate = end.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
		var schoolDate = today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

		var students = (await directory.GetPopulationAsync(new() { Population = "Former" }))
			.Where(student => student.Status == StudentLifeCycleStatusEnum.Left);
		var enrollments = await enrollmentScope.FilterReportScopeAsync(await enrollmentScope.GetQueryableAsync(), input);
		var exitTypes = input.ListFilters?.ExitTypes ?? [];
		var items = (await transitions.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		var exits = items.Where(exit => exit.Status == "Applied" && exit.AppliedAt.HasValue && exit.EffectiveDate <= schoolDate &&
			(exit.Outcome == "Withdraw" || exit.Outcome == "Transfer" || exit.Outcome == "Graduate") &&
			!items.Any(correction => correction.CorrectionOfId == exit.Id && correction.Status == "Applied"));
		// Apply the requested filters after choosing the latest exit so an older exit cannot replace it.
		return from student in students
			join exit in exits on student.Id equals exit.StudentId
			join enrollment in enrollments on exit.SourceEnrollmentId equals (Guid?)enrollment.Id
			where exit.EffectiveDate >= firstDate && exit.EffectiveDate <= lastDate &&
				enrollment.StudentId == student.Id && enrollment.AcademicYearId == exit.AcademicYearId &&
				(exitTypes.Length == 0 || Enumerable.Contains(exitTypes, exit.Outcome)) &&
				exit.Id == exits.Where(candidate => candidate.StudentId == student.Id)
					.OrderByDescending(candidate => candidate.EffectiveDate).ThenByDescending(candidate => candidate.AppliedAt)
					.ThenByDescending(candidate => candidate.Id).Select(candidate => candidate.Id).FirstOrDefault()
			select new ExitPlacement { Student = student, Exit = exit, Enrollment = enrollment };
	}

	private sealed class ExitPlacement
	{
		public required Student Student { get; init; }
		public required StudentRecordTransition Exit { get; init; }
		public required StudentEnrollment Enrollment { get; init; }
	}
}
