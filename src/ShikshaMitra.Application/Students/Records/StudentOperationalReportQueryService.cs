using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using static ShikshaMitra.Students.Records.StudentOperationalReportTypes;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public partial class StudentOperationalReportQueryService(StudentRecordReportPopulation population,
	StudentDirectoryQueryService directory, StudentRecordsEnrollmentScopeService enrollmentScope,
	StudentRecordsPolicyResolver policies, StudentRecordsAccessService access,
	IStudentRecordProfileAppService profiles, StudentRecordSectionReader sections,
	IRepository<Standard, Guid> standards, IRepository<Division, Guid> divisions,
	IRepository<StudentCommunicationDetail, Guid> addresses, IRepository<StudentContactDetail, Guid> contacts,
	IRepository<StudentRecordTransition, Guid> transitions)
	: ApplicationService, ITransientDependency
{
	private static readonly string[] RegisterColumns = ["Student", "GR number", "Board", "Medium", "Class", "Division", "Status"];

	internal async Task<StudentRecordReportPreviewDto> GenerateAsync(StudentRecordReportInput input)
	{
		Validate(input);
		var result = new StudentRecordReportPreviewDto
		{
			AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
			ExportSubjects = [],
			Columns = input.ReportType switch
			{
				AddressLabels => ["Student", "Address"],
				DetailForm => ["Section", "Field", "Value"],
				Register => [.. RegisterColumns],
				RegisterWithAddress => [.. RegisterColumns, "Local address", "Permanent address"],
				Verification => ["Student", "GR number", "Class", "Division", "Issues"],
				_ => throw new BusinessException("Students:Records:InvalidReport")
			}
		};
		var cohort = await GetCohortAsync(input, null);
		if (input.ReportType == DetailForm)
		{
			await AddDetailAsync(result, input, cohort);
			return result;
		}

		var rows = await GetRowsAsync(input, cohort);
		var labels = input.ReportType == AddressLabels;
		result.TotalCount = await AsyncExecuter.LongCountAsync(rows);
		if (labels)
			result.SkippedCount = await AsyncExecuter.LongCountAsync(cohort) - result.TotalCount;
		if (input.SkipCount >= result.TotalCount) return result;

		var ordered = labels ? rows.OrderBy(row => row.Name).ThenBy(row => row.StudentId) :
			rows.OrderBy(row => row.GrNumber == null).ThenBy(row => row.GrNumber).ThenBy(row => row.StudentId);
		foreach (var row in await AsyncExecuter.ToListAsync(ordered.Skip(input.SkipCount).Take(input.MaxResultCount)))
		{
			result.Rows.Add(FormatRow(row, input.ReportType));
			result.ExportSubjects.Add(row.ToSubject());
		}
		return result;
	}

	internal async Task<List<StudentRecordReportSubject>> GetVisibleSubjectsAsync(StudentRecordReportInput input, Guid[] studentIds)
	{
		Validate(input);
		if (studentIds.Length == 0) return [];
		var cohort = await GetCohortAsync(input, studentIds);
		if (input.ReportType == DetailForm)
		{
			var subject = await FindDetailSubjectAsync(cohort);
			if (subject == null) return [];
			await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View);
			await access.EnsureReadableAsync(subject.StudentId);
			return [subject];
		}

		var rows = await GetRowsAsync(input, cohort);
		return await AsyncExecuter.ToListAsync(rows.Select(row => new StudentRecordReportSubject(row.StudentId, row.EnrollmentId,
			row.ProfileYearId, null, row.StandardId, row.DivisionId)));
	}

	private async Task<IQueryable<StudentRecordReportPopulation.ActivePlacement>> GetCohortAsync(StudentRecordReportInput input, Guid[]? studentIds)
	{
		if (input.ReportType is AddressLabels or Verification)
		{
			var active = await population.GetActivePlacementsAsync(input);
			return studentIds == null ? active : active.Where(item => Enumerable.Contains(studentIds, item.Student.Id));
		}

		var students = await directory.GetPopulationAsync(new() { StudentId = input.StudentId });
		if (studentIds != null) students = students.Where(student => Enumerable.Contains(studentIds, student.Id));
		var enrollments = await enrollmentScope.FilterHierarchyAsync(await enrollmentScope.GetQueryableAsync(), input.BoardId, input.MediumId);
		// Onboarding and Records create enrollments at activation. Draft placement and seat reservations have no enrollment row.
		return from enrollment in enrollments
			join student in students on enrollment.StudentId equals student.Id
			where enrollment.AcademicYearId == input.AcademicYearId &&
				(!input.StandardId.HasValue || enrollment.StandardId == input.StandardId) &&
				(!input.DivisionId.HasValue || enrollment.DivisionId == input.DivisionId)
			select new StudentRecordReportPopulation.ActivePlacement { Student = student, Enrollment = enrollment };
	}

	private async Task<IQueryable<OperationalRow>> GetRowsAsync(StudentRecordReportInput input,
		IQueryable<StudentRecordReportPopulation.ActivePlacement> cohort)
	{
		var year = input.AcademicYearId!.Value;
		var labels = input.ReportType == AddressLabels;
		var showAddress = labels || input.ReportType == RegisterWithAddress;
		var verification = input.ReportType == Verification;
		var register = input.ReportType is Register or RegisterWithAddress;
		var canViewTransfers = register && await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.Records_Transitions.View);
		var masks = await GetPolicyYearsAsync(cohort, year);
		var identityYears = masks.IdentityYears;
		var contactYears = masks.ContactYears;
		var identityWithoutYear = masks.IdentityWithoutYear;
		var contactWithoutYear = masks.ContactWithoutYear;
		var classOptions = (await standards.GetQueryableAsync()).Where(standard => standard.TenantId == CurrentTenant.Id &&
			standard.EducationMediumStage.TenantId == CurrentTenant.Id && standard.EducationMediumStage.EducationMedium.TenantId == CurrentTenant.Id &&
			standard.EducationMediumStage.EducationMedium.EducationBoard.TenantId == CurrentTenant.Id &&
			standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == year).Select(standard => new
			{
				Id = (Guid?)standard.Id,
				standard.Name,
				Medium = standard.EducationMediumStage.EducationMedium.Name,
				Board = (EducationBoardType?)standard.EducationMediumStage.EducationMedium.EducationBoard.Type
			});
		var divisionOptions = (await divisions.GetQueryableAsync()).Where(division => division.TenantId == CurrentTenant.Id);
		var addressOptions = (await addresses.GetQueryableAsync()).Where(address => showAddress && address.TenantId == CurrentTenant.Id);
		var events = (await transitions.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		var today = DateTime.SpecifyKind(AdmissionCycleWindowEvaluator.GetInstitutionDate(Clock.Now), DateTimeKind.Utc);
		var statusEvents = events.Where(item => register && item.AcademicYearId == year && item.Status == "Applied" && item.AppliedAt.HasValue &&
			item.EffectiveDate <= today && (item.Outcome == "Withdraw" || item.Outcome == "Transfer" || item.Outcome == "Graduate" || item.Outcome == "Return") &&
			!events.Any(correction => correction.CorrectionOfId == item.Id && correction.Status == "Applied"));
		var rows = from member in cohort
			join standard in classOptions on member.Enrollment.StandardId equals standard.Id into matchedClasses
			from standard in matchedClasses.DefaultIfEmpty()
			join division in divisionOptions on new { member.Enrollment.StandardId, member.Enrollment.DivisionId }
				equals new { StandardId = (Guid?)division.StandardId, DivisionId = (Guid?)division.Id } into matchedDivisions
			from division in matchedDivisions.DefaultIfEmpty()
			let student = member.Student
			let sourceYear = student.AcademicYearId
			let identityVisible = sourceYear.HasValue ? Enumerable.Contains(identityYears, sourceYear.Value) : identityWithoutYear
			let contactVisible = sourceYear.HasValue ? Enumerable.Contains(contactYears, sourceYear.Value) : contactWithoutYear
			let addressKey = contactVisible ? (Guid?)student.Id : null
			join address in addressOptions on addressKey equals (Guid?)address.Id into matchedAddresses
			from address in matchedAddresses.DefaultIfEmpty()
			let dob = student.AdditionalDetail!.DateOfBirth
			let contact = student.ContactDetail
			let grNumber = student.GrNumber != null && student.GrNumber!.Trim() != "" ? student.GrNumber!.Trim() :
				student.GrNo.HasValue ? student.GrNo!.Value.ToString() : null
			select new OperationalRow
			{
				StudentId = student.Id,
				EnrollmentId = member.Enrollment.Id,
				ProfileYearId = sourceYear,
				StandardId = member.Enrollment.StandardId,
				DivisionId = member.Enrollment.DivisionId,
				Name = identityVisible ? ((student.FirstName ?? "") + " " + (student.MiddleName ?? "") + " " + (student.LastName ?? "")).Replace("  ", " ").Trim() : null,
				GrNumber = identityVisible && !labels ? grNumber : null,
				Class = standard.Name,
				Division = division == null ? null : division.Name,
				Board = standard.Board,
				Medium = standard.Medium,
				Active = member.Enrollment.IsActive,
				CurrentStatus = sourceYear == year ? student.Status : null,
				StatusOutcome = statusEvents.Where(item => item.StudentId == student.Id && (item.Outcome == "Return"
						? item.TargetEnrollmentId == member.Enrollment.Id : item.SourceEnrollmentId == member.Enrollment.Id))
					.OrderByDescending(item => item.EffectiveDate).ThenByDescending(item => item.AppliedAt).ThenByDescending(item => item.Id)
					.Select(item => item.Outcome == "Return" || item.Outcome == "Transfer" && canViewTransfers ? item.Outcome : "Left")
					.FirstOrDefault(),
				MissingGrNumber = verification && identityVisible && grNumber == null,
				MissingBirthDate = verification && contactVisible && (!dob.HasValue || dob == DateTimeOffset.MinValue || dob == DateTimeOffset.MaxValue),
				MissingDivision = verification && division == null,
				MissingPhone = verification && contactVisible && (contact == null || contact!.TenantId != CurrentTenant.Id ||
					string.IsNullOrWhiteSpace(contact!.PrimaryContactNo)),
				HasLocalAddress = !string.IsNullOrWhiteSpace(address.LocalAddress!.Address1) || !string.IsNullOrWhiteSpace(address.LocalAddress!.Address2) ||
					!string.IsNullOrWhiteSpace(address.LocalAddress!.Address3),
				HasPermanentAddress = !string.IsNullOrWhiteSpace(address.PermanentAddress!.Address1) || !string.IsNullOrWhiteSpace(address.PermanentAddress!.Address2) ||
					!string.IsNullOrWhiteSpace(address.PermanentAddress!.Address3),
				LocalAddress = new ReportAddress(address.LocalAddress!.Address1, address.LocalAddress!.Address2, address.LocalAddress!.Address3,
					address.LocalAddress!.City, address.LocalAddress!.State!.Name, address.LocalAddress!.Country!.Name, address.LocalAddress!.Pincode),
				PermanentAddress = new ReportAddress(address.PermanentAddress!.Address1, address.PermanentAddress!.Address2, address.PermanentAddress!.Address3,
					address.PermanentAddress!.City, address.PermanentAddress!.State!.Name, address.PermanentAddress!.Country!.Name, address.PermanentAddress!.Pincode)
			};
		if (labels) return rows.Where(row => row.Name != null && row.Name != "" && (row.HasLocalAddress || row.HasPermanentAddress));
		if (verification) return rows.Where(row => row.MissingGrNumber || row.MissingBirthDate || row.MissingDivision || row.MissingPhone);
		return rows;
	}

	private static Dictionary<string, string?> FormatRow(OperationalRow row, string reportType)
	{
		var name = string.IsNullOrWhiteSpace(row.Name) ? "Restricted student" : row.Name;
		if (reportType == AddressLabels)
			return new() { ["Student"] = name, ["Address"] = row.HasLocalAddress ? row.LocalAddress.Format() : row.PermanentAddress.Format() };
		var result = new Dictionary<string, string?>
		{
			["Student"] = name,
			["GR number"] = row.GrNumber,
			["Class"] = row.Class ?? "Unassigned class",
			["Division"] = row.Division ?? "Unassigned division"
		};
		if (reportType == Verification)
		{
			var issues = new List<string>();
			if (row.MissingGrNumber) issues.Add("Missing GR number");
			if (row.MissingBirthDate) issues.Add("Missing date of birth");
			if (row.MissingDivision) issues.Add("Missing division");
			if (row.MissingPhone) issues.Add("Missing primary phone");
			result["Issues"] = string.Join(", ", issues);
			return result;
		}
		result["Board"] = row.Board is { } board ? EducationBoardNames.DisplayName(board) : "Unassigned board";
		result["Medium"] = row.Medium ?? "Unassigned medium";
		result["Status"] = row.Active && row.CurrentStatus is not (StudentLifeCycleStatusEnum.Left or StudentLifeCycleStatusEnum.InActive) ? "Enrolled" :
			row.StatusOutcome == "Transfer" ? "Transferred" :
			row.StatusOutcome == "Left" || row.CurrentStatus == StudentLifeCycleStatusEnum.Left ? "Left" : "Inactive";
		if (reportType == RegisterWithAddress)
		{
			result["Local address"] = row.LocalAddress.Format();
			result["Permanent address"] = row.PermanentAddress.Format();
		}
		return result;
	}

	private static void Validate(StudentRecordReportInput input)
	{
		StudentOperationalReportTypes.Validate(input);
		if (!IsRecordsReport(input.ReportType) || input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100 ||
			new[] { input.BoardId, input.MediumId, input.StandardId, input.DivisionId }.Any(id => id == Guid.Empty))
			throw new BusinessException("Students:Records:InvalidReport");
	}

	private sealed class OperationalRow
	{
		public Guid StudentId { get; init; }
		public Guid EnrollmentId { get; init; }
		public Guid? ProfileYearId { get; init; }
		public Guid? StandardId { get; init; }
		public Guid? DivisionId { get; init; }
		public string? Name { get; init; }
		public string? GrNumber { get; init; }
		public string? Class { get; init; }
		public string? Division { get; init; }
		public EducationBoardType? Board { get; init; }
		public string? Medium { get; init; }
		public bool Active { get; init; }
		public StudentLifeCycleStatusEnum? CurrentStatus { get; init; }
		public string? StatusOutcome { get; init; }
		public bool MissingGrNumber { get; init; }
		public bool MissingBirthDate { get; init; }
		public bool MissingDivision { get; init; }
		public bool MissingPhone { get; init; }
		public bool HasLocalAddress { get; init; }
		public bool HasPermanentAddress { get; init; }
		public required ReportAddress LocalAddress { get; init; }
		public required ReportAddress PermanentAddress { get; init; }

		internal StudentRecordReportSubject ToSubject() => new(StudentId, EnrollmentId, ProfileYearId, null, StandardId, DivisionId);
	}

	private sealed record ReportAddress(string? Address1, string? Address2, string? Address3, string? City, string? State, string? Country, string? Pincode)
	{
		internal string? Format()
		{
			if (new[] { Address1, Address2, Address3, City, State, Country, Pincode }.All(string.IsNullOrWhiteSpace)) return null;
			var locality = string.Join(", ", new[] { City, State, Pincode }.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim()));
			return string.Join("\n", new[] { Address1, Address2, Address3, locality, Country }
				.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim()));
		}
	}
}
