using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentActiveListReportQueryService(StudentRecordReportPopulation population,
	StudentRecordsPolicyResolver policies, StudentRecordsAccessService access,
	IRepository<Standard, Guid> standards, IRepository<Division, Guid> divisions,
	IRepository<StudentContactDetail, Guid> contacts) : ApplicationService, ITransientDependency
{
	internal const string DivisionReport = "DivisionStudentList";
	internal const string GrNumberReport = "GrNumberStudentList";
	internal const string AgeReport = "AgeStudentList";
	internal const string ContactReport = "StudentContactList";
	internal const string SerialColumn = "Serial no.";
	internal const string RollColumn = "Roll number";
	internal const string AgeColumn = "Age (years)";
	private static readonly string[] BaseColumns = ["Student", "GR number", "Board", "Medium", "Class", "Division"];

	internal async Task<StudentRecordReportPreviewDto> GenerateAsync(StudentRecordReportInput input)
	{
		var cohort = await population.GetActivePlacementsAsync(input);
		var total = await AsyncExecuter.LongCountAsync(cohort);
		var result = new StudentRecordReportPreviewDto
		{
			AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
			Columns = input.ReportType switch
			{
				DivisionReport => [SerialColumn, .. BaseColumns, RollColumn],
				AgeReport => [.. BaseColumns, AgeColumn],
				GrNumberReport => [.. BaseColumns],
				ContactReport => ["Student", "GR number", "Class", "Division", "Primary phone"],
				_ => throw new BusinessException("Students:Records:InvalidReport")
			},
			TotalCount = total,
			ExportSubjects = []
		};
		if (input.SkipCount >= total) return result;

		var year = input.AcademicYearId!.Value;
		var people = await JoinPlacementsAsync(cohort, year, input.ReportType);
		if (input.ReportType == DivisionReport)
		{
			var ordered = people.OrderBy(row => row.StandardMissing).ThenBy(row => row.Board).ThenBy(row => row.Medium)
				.ThenBy(row => row.StageOrder).ThenBy(row => row.ClassOrder).ThenBy(row => row.Class).ThenBy(row => row.StandardId)
				.ThenBy(row => row.DivisionMissing).ThenBy(row => row.DivisionOrder).ThenBy(row => row.Division).ThenBy(row => row.DivisionId)
				.ThenBy(row => !row.RollNumber.HasValue).ThenBy(row => row.RollNumber).ThenBy(row => row.Name).ThenBy(row => row.StudentId);
			var page = await AsyncExecuter.ToListAsync(ordered.Skip(input.SkipCount).Take(input.MaxResultCount));
			if (page.Count == 0) return result;
			var first = page[0];
			var priorInFirstDivision = input.SkipCount == 0 ? 0 : await AsyncExecuter.LongCountAsync(ordered.Take(input.SkipCount)
				.Where(row => row.StandardId == first.StandardId && row.DivisionId == first.DivisionId));
			foreach (var division in page.GroupBy(row => (row.StandardId, row.DivisionId)))
			{
				var serial = division.Key == (first.StandardId, first.DivisionId) ? priorInFirstDivision : 0;
				foreach (var student in division)
				{
					var row = Format(student);
					row[SerialColumn] = (++serial).ToString(CultureInfo.InvariantCulture);
					row[RollColumn] = student.RollNumber?.ToString(CultureInfo.InvariantCulture);
					Add(result, student, row);
				}
			}
			return result;
		}

		var listOrder = input.ReportType == AgeReport ? OrderByAge(people, input.AgeAsOf!.Value) :
			people.OrderBy(row => row.GrNumber == null).ThenBy(row => row.GrNumber).ThenBy(row => row.StudentId);
		if (input.ReportType == ContactReport)
		{
			await AddContactPageAsync(result, listOrder, input);
			return result;
		}
		var listPage = await AsyncExecuter.ToListAsync(listOrder.Skip(input.SkipCount).Take(input.MaxResultCount));
		foreach (var student in listPage)
		{
			var row = Format(student);
			if (input.AgeAsOf is { } asOf)
				row[AgeColumn] = student.AgeVisible ? StudentDemographicReportQueryService.AgeOn(student.BirthDate, asOf)
					?.ToString(CultureInfo.InvariantCulture) ?? "Not recorded" : null;
			Add(result, student, row);
		}
		return result;
	}

	private async Task AddContactPageAsync(StudentRecordReportPreviewDto result, IQueryable<ListStudent> ordered,
		StudentRecordReportInput input)
	{
		var contactDetails = (await contacts.GetQueryableAsync()).Where(contact => contact.TenantId == CurrentTenant.Id);
		var page = from student in ordered.Skip(input.SkipCount).Take(input.MaxResultCount)
			join contact in contactDetails on student.StudentId equals contact.Id into matchedContacts
			from contact in matchedContacts.DefaultIfEmpty()
			orderby student.GrNumber == null, student.GrNumber, student.StudentId
			select new { Student = student, Phone = student.ContactVisible && contact != null ? contact.PrimaryContactNo : null };
		foreach (var item in await AsyncExecuter.ToListAsync(page))
			Add(result, item.Student, new()
			{
				["Student"] = item.Student.Name ?? "Restricted student",
				["GR number"] = item.Student.GrNumber,
				["Class"] = item.Student.Class ?? "Unassigned class",
				["Division"] = item.Student.Division ?? "Unassigned division",
				["Primary phone"] = string.IsNullOrWhiteSpace(item.Phone) ? null : item.Phone.Trim()
			});
	}

	internal async Task<List<StudentRecordReportSubject>> GetVisibleSubjectsAsync(StudentRecordReportInput input, Guid[] studentIds)
	{
		var scoped = await population.GetActivePlacementsAsync(input);
		return await AsyncExecuter.ToListAsync(scoped.Where(member => Enumerable.Contains(studentIds, member.Student.Id))
			.Select(member => new StudentRecordReportSubject(member.Student.Id, member.Enrollment.Id, member.Student.AcademicYearId, null, null, null)));
	}

	private async Task<IQueryable<ListStudent>> JoinPlacementsAsync(
		IQueryable<StudentRecordReportPopulation.ActivePlacement> cohort, Guid year, string reportType)
	{
		var years = await AsyncExecuter.ToListAsync(cohort.Select(row => row.Student.AcademicYearId).Distinct());
		var roles = await access.GetDatabaseRoleNamesAsync();
		var selected = (await policies.ResolveAsync(year)).Policy;
		var identityYears = new List<Guid>();
		var ageYears = new List<Guid>();
		var contactYears = new List<Guid>();
		var identityWithoutYear = false;
		var ageWithoutYear = false;
		var contactWithoutYear = false;
		foreach (var sourceYear in years)
		{
			var source = sourceYear == year ? selected : (await policies.ResolveAsync(sourceYear)).Policy;
			var canReadIdentity = !selected.IsMasked("Identity", roles) && !source.IsMasked("Identity", roles);
			var canReadAge = reportType == AgeReport && !StudentRecordVisibility.IsMasked(selected, "general", roles) &&
				!StudentRecordVisibility.IsMasked(source, "general", roles);
			var canReadContact = reportType == ContactReport && canReadIdentity &&
				!StudentRecordVisibility.IsMasked(selected, "communication", roles) &&
				!StudentRecordVisibility.IsMasked(source, "communication", roles);
			if (sourceYear is { } id)
			{
				if (canReadIdentity) identityYears.Add(id);
				if (canReadAge) ageYears.Add(id);
				if (canReadContact) contactYears.Add(id);
			}
			else
			{
				identityWithoutYear = canReadIdentity;
				ageWithoutYear = canReadAge;
				contactWithoutYear = canReadContact;
			}
		}

		var identityYearIds = identityYears.ToArray();
		var ageYearIds = ageYears.ToArray();
		var contactYearIds = contactYears.ToArray();
		var classOptions = (await standards.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id &&
			item.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == year)
			.Select(item => new
			{
				Id = (Guid?)item.Id, item.Name, item.SortOrder,
				StageOrder = item.EducationMediumStage.SortOrder,
				Medium = item.EducationMediumStage.EducationMedium.Name,
				Board = (EducationBoardType?)item.EducationMediumStage.EducationMedium.EducationBoard.Type
			});
		var divisionOptions = (await divisions.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		return from member in cohort
			join schoolClass in classOptions on member.Enrollment.StandardId equals schoolClass.Id into matchedClasses
			from schoolClass in matchedClasses.DefaultIfEmpty()
			join division in divisionOptions on new { member.Enrollment.StandardId, member.Enrollment.DivisionId }
				equals new { StandardId = (Guid?)division.StandardId, DivisionId = (Guid?)division.Id } into matchedDivisions
			from division in matchedDivisions.DefaultIfEmpty()
			let student = member.Student
			let sourceYear = student.AcademicYearId
			let visible = sourceYear.HasValue ? Enumerable.Contains(identityYearIds, sourceYear.Value) : identityWithoutYear
			let ageVisible = sourceYear.HasValue ? Enumerable.Contains(ageYearIds, sourceYear.Value) : ageWithoutYear
			select new ListStudent
			{
				StudentId = student.Id,
				EnrollmentId = member.Enrollment.Id,
				ProfileYear = sourceYear,
				Name = visible ? ((student.FirstName ?? "") + " " + (student.MiddleName ?? "") + " " + (student.LastName ?? "")).Replace("  ", " ").Trim() : null,
				GrNumber = !visible ? null : (student.GrNumber != null && student.GrNumber!.Trim() != "" ? student.GrNumber :
					student.GrNo.HasValue ? student.GrNo!.Value.ToString() : null),
				BirthDate = ageVisible && student.AdditionalDetail != null ? student.AdditionalDetail!.DateOfBirth : null,
				AgeVisible = ageVisible,
				ContactVisible = sourceYear.HasValue ? Enumerable.Contains(contactYearIds, sourceYear.Value) : contactWithoutYear,
				StandardId = member.Enrollment.StandardId,
				DivisionId = member.Enrollment.DivisionId,
				RollNumber = visible ? member.Enrollment.RollNumber : null,
				Board = schoolClass.Board,
				Medium = schoolClass.Medium,
				Class = schoolClass.Name,
				StageOrder = (int?)schoolClass.StageOrder,
				ClassOrder = (int?)schoolClass.SortOrder,
				StandardMissing = !schoolClass.Id.HasValue,
				Division = division == null ? null : division.Name,
				DivisionOrder = division == null ? null : division.SortOrder,
				DivisionMissing = division == null
			};
	}

	private static IQueryable<ListStudent> OrderByAge(IQueryable<ListStudent> students, DateOnly asOf)
	{
		var cutoff = asOf.Year * 10000 + asOf.Month * 100 + asOf.Day;
		var fallback = new DateTimeOffset(1, 1, 2, 0, 0, 0, TimeSpan.Zero);
		return from student in students
			let dob = student.BirthDate
			let hasDate = dob.HasValue && dob.Value != DateTimeOffset.MinValue && dob.Value != DateTimeOffset.MaxValue
			let birth = (hasDate ? dob!.Value : fallback).UtcDateTime.AddMinutes(StudentBirthdayOccurrences.SchoolDateOffsetMinutes)
			let dateKey = birth.Year * 10000 + birth.Month * 100 + birth.Day
			let validDate = hasDate && dateKey <= cutoff
			orderby !validDate, validDate ? dateKey : 0 descending, student.StudentId
			select student;
	}

	private static Dictionary<string, string?> Format(ListStudent student) => new()
	{
		["Student"] = student.Name ?? "Restricted student",
		["GR number"] = student.GrNumber,
		["Board"] = student.Board is { } board ? EducationBoardNames.DisplayName(board) : "Unassigned board",
		["Medium"] = student.Medium ?? "Unassigned medium",
		["Class"] = student.Class ?? "Unassigned class",
		["Division"] = student.Division ?? "Unassigned division"
	};

	private static void Add(StudentRecordReportPreviewDto result, ListStudent student, Dictionary<string, string?> row)
	{
		result.Rows.Add(row);
		result.ExportSubjects!.Add(new(student.StudentId, student.EnrollmentId, student.ProfileYear));
	}

	private sealed class ListStudent
	{
		public Guid StudentId { get; init; }
		public Guid EnrollmentId { get; init; }
		public Guid? ProfileYear { get; init; }
		public string? Name { get; init; }
		public string? GrNumber { get; init; }
		public DateTimeOffset? BirthDate { get; init; }
		public bool AgeVisible { get; init; }
		public bool ContactVisible { get; init; }
		public Guid? StandardId { get; init; }
		public Guid? DivisionId { get; init; }
		public int? RollNumber { get; init; }
		public EducationBoardType? Board { get; init; }
		public string? Medium { get; init; }
		public string? Class { get; init; }
		public int? StageOrder { get; init; }
		public int? ClassOrder { get; init; }
		public bool StandardMissing { get; init; }
		public string? Division { get; init; }
		public int? DivisionOrder { get; init; }
		public bool DivisionMissing { get; init; }
	}
}
