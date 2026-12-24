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
	private static readonly string[] EnhancedRegisterColumns = ["GR Number", "Student", "Board", "Medium", "Class", "Division", "Roll Number", "Status"];

	internal async Task<StudentRecordReportPreviewDto> GenerateAsync(StudentRecordReportInput input)
	{
		Validate(input);
		var enhanced = input.ListFilters != null;
		var result = new StudentRecordReportPreviewDto
		{
			AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
			ExportSubjects = [],
			Columns = input.ReportType switch
			{
				AddressLabels => enhanced ? ["Student", "Address", "Address Source"] : ["Student", "Address"],
				DetailForm => ["Section", "Field", "Value"],
				Register => enhanced ? [.. EnhancedRegisterColumns] : [.. RegisterColumns],
				RegisterWithAddress => enhanced ? [.. EnhancedRegisterColumns, "Local Address", "Permanent Address"] : [.. RegisterColumns, "Local address", "Permanent address"],
				Verification => enhanced ? ["GR Number", "Student", "Class", "Division", "Missing Details", "Issue Count"] : ["Student", "GR number", "Class", "Division", "Issues"],
				_ => throw new BusinessException("Students:Records:InvalidReport")
			}
		};
		var cohort = await GetCohortAsync(input, null);
		if (input.ReportType == DetailForm)
		{
			await AddDetailAsync(result, input, cohort);
			return result;
		}

		var source = await GetRowsAsync(input, cohort, applyFilters: !enhanced);
		var labels = input.ReportType == AddressLabels;
		var rows = enhanced ? ApplyOperationalFilters(source, input) : source;
		result.TotalCount = await AsyncExecuter.LongCountAsync(rows);
		if (enhanced)
			result.Summary = await ReadOperationalSummaryAsync(input, source, rows, result.TotalCount);
		else if (labels)
			result.SkippedCount = await AsyncExecuter.LongCountAsync(cohort) - result.TotalCount;
		if (input.SkipCount >= result.TotalCount) return result;

		var ordered = labels ? rows.OrderBy(row => row.Name).ThenBy(row => row.StudentId) :
			rows.OrderBy(row => row.GrNumber == null).ThenBy(row => row.GrNumber).ThenBy(row => row.StudentId);
		foreach (var row in await AsyncExecuter.ToListAsync(ordered.Skip(input.SkipCount).Take(input.MaxResultCount)))
		{
			result.Rows.Add(FormatRow(row, input.ReportType, enhanced));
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
		var enrollments = await enrollmentScope.FilterReportScopeAsync(await enrollmentScope.GetQueryableAsync(), input);
		// Onboarding and Records create enrollments at activation. Draft placement and seat reservations have no enrollment row.
		return from enrollment in enrollments
			join student in students on enrollment.StudentId equals student.Id
			where enrollment.AcademicYearId == input.AcademicYearId
			select new StudentRecordReportPopulation.ActivePlacement { Student = student, Enrollment = enrollment };
	}

	private async Task<IQueryable<OperationalRow>> GetRowsAsync(StudentRecordReportInput input,
		IQueryable<StudentRecordReportPopulation.ActivePlacement> cohort, bool applyFilters = true)
	{
		var year = input.AcademicYearId!.Value;
		var labels = input.ReportType == AddressLabels;
		var showAddress = labels || input.ReportType == RegisterWithAddress;
		var verification = input.ReportType == Verification;
		var enhancedVerification = verification && input.ListFilters != null;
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
			let statusOutcome = statusEvents.Where(item => item.StudentId == student.Id && (item.Outcome == "Return"
					? item.TargetEnrollmentId == member.Enrollment.Id : item.SourceEnrollmentId == member.Enrollment.Id))
				.OrderByDescending(item => item.EffectiveDate).ThenByDescending(item => item.AppliedAt).ThenByDescending(item => item.Id)
				.Select(item => item.Outcome == "Return" || item.Outcome == "Transfer" && canViewTransfers ? item.Outcome : "Left")
				.FirstOrDefault()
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
				RollNumber = identityVisible ? member.Enrollment.RollNumber : null,
				ContactVisible = contactVisible,
				Status = member.Enrollment.IsActive && (sourceYear != year ||
					student.Status != StudentLifeCycleStatusEnum.Left && student.Status != StudentLifeCycleStatusEnum.InActive) ? "Enrolled" :
					statusOutcome == "Transfer" ? "Transferred" :
					statusOutcome == "Left" || sourceYear == year && student.Status == StudentLifeCycleStatusEnum.Left ? "Left" : "Inactive",
				MissingGrNumber = verification && identityVisible && grNumber == null,
				MissingBirthDate = verification && contactVisible && (!dob.HasValue || dob == DateTimeOffset.MinValue || dob == DateTimeOffset.MaxValue),
				MissingDivision = verification && division == null,
				MissingPhone = verification && contactVisible && (contact == null || contact!.TenantId != CurrentTenant.Id ||
					string.IsNullOrWhiteSpace(contact!.PrimaryContactNo)),
				MissingGender = enhancedVerification && identityVisible && contactVisible && (student.AdditionalDetail == null ||
					(student.AdditionalDetail.Gender != GenderEnum.Male && student.AdditionalDetail.Gender != GenderEnum.Female && student.AdditionalDetail.Gender != GenderEnum.Other)),
				MissingRollNumber = enhancedVerification && identityVisible && division != null && !member.Enrollment.RollNumber.HasValue,
				HasLocalAddress = !string.IsNullOrWhiteSpace(address.LocalAddress!.Address1) || !string.IsNullOrWhiteSpace(address.LocalAddress!.Address2) ||
					!string.IsNullOrWhiteSpace(address.LocalAddress!.Address3),
				HasPermanentAddress = !string.IsNullOrWhiteSpace(address.PermanentAddress!.Address1) || !string.IsNullOrWhiteSpace(address.PermanentAddress!.Address2) ||
					!string.IsNullOrWhiteSpace(address.PermanentAddress!.Address3),
				LocalAddress = new ReportAddress(address.LocalAddress!.Address1, address.LocalAddress!.Address2, address.LocalAddress!.Address3,
					address.LocalAddress!.City, address.LocalAddress!.State!.Name, address.LocalAddress!.Country!.Name, address.LocalAddress!.Pincode),
				PermanentAddress = new ReportAddress(address.PermanentAddress!.Address1, address.PermanentAddress!.Address2, address.PermanentAddress!.Address3,
					address.PermanentAddress!.City, address.PermanentAddress!.State!.Name, address.PermanentAddress!.Country!.Name, address.PermanentAddress!.Pincode)
			};
		if (input.ListFilters != null) return applyFilters ? ApplyOperationalFilters(rows, input) : rows;
		if (labels) return rows.Where(row => row.Name != null && row.Name != "" && (row.HasLocalAddress || row.HasPermanentAddress));
		if (verification) return rows.Where(row => row.MissingGrNumber || row.MissingBirthDate || row.MissingDivision || row.MissingPhone);
		return rows;
	}

	private static IQueryable<OperationalRow> ApplyOperationalFilters(IQueryable<OperationalRow> rows, StudentRecordReportInput input)
	{
		var filters = input.ListFilters!;
		if (input.ReportType == Verification)
		{
			var issues = filters.VerificationIssues ?? [];
			var gr = issues.Length == 0 || issues.Contains("GrNumber");
			var birth = issues.Length == 0 || issues.Contains("BirthDate");
			var division = issues.Length == 0 || issues.Contains("Division");
			var phone = issues.Length == 0 || issues.Contains("PrimaryPhone");
			var gender = issues.Length == 0 || issues.Contains("Gender");
			var roll = issues.Length == 0 || issues.Contains("RollNumber");
			return rows.Where(row => gr && row.MissingGrNumber || birth && row.MissingBirthDate || division && row.MissingDivision ||
				phone && row.MissingPhone || gender && row.MissingGender || roll && row.MissingRollNumber);
		}
		if (filters.Statuses is { Length: > 0 } statuses)
			rows = rows.Where(row => Enumerable.Contains(statuses, row.Status));
		var addresses = filters.AddressAvailability ?? [];
		if (input.ReportType == AddressLabels)
		{
			var local = addresses.Length == 0 || addresses.Contains("Local");
			var permanent = addresses.Length == 0 || addresses.Contains("Permanent");
			var missing = addresses.Contains("Missing");
			return rows.Where(row => row.Name != null && row.Name != "" && row.ContactVisible &&
				(row.HasLocalAddress ? local : row.HasPermanentAddress ? permanent : missing));
		}
		if (addresses.Length > 0)
		{
			var local = addresses.Contains("Local");
			var permanent = addresses.Contains("Permanent");
			var missing = addresses.Contains("Missing");
			rows = rows.Where(row => row.ContactVisible && (local && row.HasLocalAddress ||
				permanent && row.HasPermanentAddress || missing && !row.HasLocalAddress && !row.HasPermanentAddress));
		}
		return rows;
	}

	private async Task<Dictionary<string, int>> ReadOperationalSummaryAsync(StudentRecordReportInput input,
		IQueryable<OperationalRow> source, IQueryable<OperationalRow> rows, long total)
	{
		var summary = new Dictionary<string, int> { [input.ReportType == AddressLabels ? "Matching Rows" : "Students"] = (int)total };
		if (input.ReportType == Verification)
		{
			var countsByIssue = await AsyncExecuter.FirstOrDefaultAsync(rows.GroupBy(_ => 1).Select(group => new
			{
				Gr = group.Sum(row => row.MissingGrNumber ? 1 : 0), Birth = group.Sum(row => row.MissingBirthDate ? 1 : 0),
				Division = group.Sum(row => row.MissingDivision ? 1 : 0), Phone = group.Sum(row => row.MissingPhone ? 1 : 0),
				Gender = group.Sum(row => row.MissingGender ? 1 : 0), Roll = group.Sum(row => row.MissingRollNumber ? 1 : 0)
			}));
			var result = new Dictionary<string, int> { ["Students With Issues"] = (int)total, ["Total Issues"] =
				(countsByIssue?.Gr ?? 0) + (countsByIssue?.Birth ?? 0) + (countsByIssue?.Division ?? 0) + (countsByIssue?.Phone ?? 0) + (countsByIssue?.Gender ?? 0) + (countsByIssue?.Roll ?? 0),
				["Missing GR Number"] = countsByIssue?.Gr ?? 0, ["Missing DOB"] = countsByIssue?.Birth ?? 0,
				["Missing Division"] = countsByIssue?.Division ?? 0, ["Missing Primary Phone"] = countsByIssue?.Phone ?? 0,
				["Missing Gender"] = countsByIssue?.Gender ?? 0, ["Missing Roll Number"] = countsByIssue?.Roll ?? 0 };
			return result;
		}
		if (input.ReportType == AddressLabels)
		{
			summary["Printable Labels"] = await AsyncExecuter.CountAsync(source.Where(row => row.ContactVisible &&
				row.Name != null && row.Name != "" && (row.HasLocalAddress || row.HasPermanentAddress)));
			summary["Missing Addresses"] = await AsyncExecuter.CountAsync(source.Where(row => row.ContactVisible && !row.HasLocalAddress && !row.HasPermanentAddress));
			return summary;
		}
		var counts = await AsyncExecuter.ToListAsync(rows.GroupBy(row => row.Status)
			.Select(group => new { Status = group.Key, Count = group.Count() }));
		foreach (var status in new[] { "Enrolled", "Inactive", "Left", "Transferred" })
			summary[status] = counts.FirstOrDefault(row => row.Status == status)?.Count ?? 0;
		if (input.ReportType == RegisterWithAddress)
			summary["Missing Addresses"] = await AsyncExecuter.CountAsync(rows.Where(row => row.ContactVisible && !row.HasLocalAddress && !row.HasPermanentAddress));
		return summary;
	}

	private static Dictionary<string, string?> FormatRow(OperationalRow row, string reportType, bool enhanced)
	{
		var name = string.IsNullOrWhiteSpace(row.Name) ? "Restricted student" : row.Name;
		if (reportType == AddressLabels)
		{
			var label = new Dictionary<string, string?> { ["Student"] = name, ["Address"] = row.HasLocalAddress ? row.LocalAddress.Format() : row.PermanentAddress.Format() };
			if (enhanced) label["Address Source"] = row.HasLocalAddress ? "Local Address" : row.HasPermanentAddress ? "Permanent Address (Fallback)" : "Missing Address";
			return label;
		}
		var result = new Dictionary<string, string?>
		{
			["Student"] = name,
			[enhanced ? "GR Number" : "GR number"] = row.GrNumber,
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
			if (enhanced)
			{
				if (row.MissingGender) issues.Add("Missing gender");
				if (row.MissingRollNumber) issues.Add("Missing roll number");
				result["Missing Details"] = string.Join(", ", issues);
				result["Issue Count"] = issues.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
			}
			else result["Issues"] = string.Join(", ", issues);
			return result;
		}
		result["Board"] = row.Board is { } board ? EducationBoardNames.DisplayName(board) : "Unassigned board";
		result["Medium"] = row.Medium ?? "Unassigned medium";
		result["Status"] = row.Status;
		if (enhanced) result["Roll Number"] = row.RollNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture);
		if (reportType == RegisterWithAddress)
		{
			result[enhanced ? "Local Address" : "Local address"] = row.LocalAddress.Format();
			result[enhanced ? "Permanent Address" : "Permanent address"] = row.PermanentAddress.Format();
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
		public int? RollNumber { get; init; }
		public bool ContactVisible { get; init; }
		public string Status { get; init; } = "";
		public bool MissingGrNumber { get; init; }
		public bool MissingBirthDate { get; init; }
		public bool MissingDivision { get; init; }
		public bool MissingPhone { get; init; }
		public bool MissingGender { get; init; }
		public bool MissingRollNumber { get; init; }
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
