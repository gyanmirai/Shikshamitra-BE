using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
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
public class StudentRecordsAdmissionReportQueryService(
	StudentDirectoryQueryService directory, StudentRecordReportPopulation population, StudentRecordsEnrollmentScopeService enrollmentScope,
	StudentRecordsAccessService access, StudentRecordsPolicyResolver policies, AdmissionApplicationScopeAccessService applicationScope,
	IUserScopeAccessService userScopes, IRepository<StudentEnrollment, Guid> enrollments,
	IRepository<StudentOnboardingCase, Guid> onboardingCases, IRepository<StudentOnboardingEvent, Guid> onboardingEvents,
	IRepository<AdmissionApplication, Guid> applications, IRepository<AdmissionOffering, Guid> offerings, IRepository<AdmissionCycle, Guid> cycles,
	IRepository<StudentRecordReturnHandoff, Guid> returns, IRepository<AcademicYear, Guid> years,
	IRepository<Standard, Guid> standards, IRepository<Division, Guid> divisions) : ApplicationService, ITransientDependency
{
	private const string ActivationDateColumn = "Activation date";
	private const string TrackColumn = "Admission track";

	internal async Task<StudentRecordReportPreviewDto> GenerateAsync(StudentRecordReportInput input)
	{
		var cohort = await GetCohortAsync(input);
		var isNewAdmissions = input.ReportType == StudentOperationalReportTypes.NewAdmissions;
		var enhanced = input.ListFilters != null;
		var result = new StudentRecordReportPreviewDto
		{
			AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()),
			Columns = enhanced ? (isNewAdmissions ? ["GR Number", "Student", "Board", "Medium", "Class", "Division", "Admission Type", "Activation Date", "Source"] :
				["GR Number", "Student", "Board", "Medium", "Class", "Division", "Admission Type"]) :
				["Student", "GR number", "Board", "Medium", "Class", "Division", isNewAdmissions ? ActivationDateColumn : TrackColumn],
			TotalCount = await AsyncExecuter.LongCountAsync(cohort),
			ExportSubjects = []
		};
		if (isNewAdmissions && !enhanced) result.Columns.Add("Source");

		var people = await WithPlacementAsync(cohort, input.AcademicYearId!.Value);
		if (enhanced && isNewAdmissions)
		{
			result.Summary = new() { ["New Students"] = (int)result.TotalCount };
			var classTotals = await AsyncExecuter.ToListAsync(people.GroupBy(row => new { row.Board, row.Medium, row.Class })
				.Select(group => new { group.Key.Board, group.Key.Medium, group.Key.Class, Count = group.Count() }));
			foreach (var group in classTotals.OrderBy(row => row.Board).ThenBy(row => row.Medium).ThenBy(row => row.Class))
				result.Summary[string.Join(" · ", new[] { group.Board is { } board ? EducationBoardNames.DisplayName(board) : "Unassigned board",
					group.Medium ?? "Unassigned medium", group.Class ?? "Unassigned class" })] = group.Count;
		}
		else if (enhanced)
		{
			var counts = await AsyncExecuter.ToListAsync(cohort.GroupBy(row => row.Track)
				.Select(group => new { Track = group.Key, Count = group.Count() }));
			result.Summary = new() { ["Total Students"] = (int)result.TotalCount };
			foreach (var track in Enum.GetValues<AdmissionTrack>())
				result.Summary[track == AdmissionTrack.Rte ? "RTE" : track.ToString()] = counts.FirstOrDefault(row => row.Track == track)?.Count ?? 0;
			result.Summary["Not Recorded"] = counts.FirstOrDefault(row => row.Track == null)?.Count ?? 0;
		}
		if (input.SkipCount >= result.TotalCount) return result;
		var ordered = isNewAdmissions
			? people.OrderByDescending(row => row.ActivatedAt).ThenBy(row => row.StudentId)
			: people.OrderBy(row => row.Board == null).ThenBy(row => row.Board).ThenBy(row => row.Medium)
				.ThenBy(row => row.StageOrder).ThenBy(row => row.ClassOrder).ThenBy(row => row.Class).ThenBy(row => row.StandardId)
				.ThenBy(row => row.Track == null).ThenBy(row => row.Track)
				.ThenBy(row => row.DivisionOrder).ThenBy(row => row.Division).ThenBy(row => row.DivisionId)
				.ThenBy(row => row.Name).ThenBy(row => row.StudentId);
		foreach (var student in await AsyncExecuter.ToListAsync(ordered.Skip(input.SkipCount).Take(input.MaxResultCount)))
		{
			var subject = Subject(student);
			var row = new Dictionary<string, string?>
			{
				["Student"] = student.Name ?? "Restricted student",
				[enhanced ? "GR Number" : "GR number"] = student.GrNumber,
				["Board"] = student.Board is { } board ? EducationBoardNames.DisplayName(board) : "Unassigned board",
				["Medium"] = student.Medium ?? "Unassigned medium",
				["Class"] = student.Class ?? "Unassigned class",
				["Division"] = student.Division ?? "Unassigned division"
			};
			if (isNewAdmissions)
			{
				row[enhanced ? "Activation Date" : ActivationDateColumn] = subject.OccurrenceDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
				row["Source"] = student.Direct ? "Direct registration" : "Inquiry";
				if (enhanced) row["Admission Type"] = student.Track == AdmissionTrack.Rte ? "RTE" : student.Track?.ToString() ?? "Not recorded";
			}
			else row[enhanced ? "Admission Type" : TrackColumn] = student.Track == AdmissionTrack.Rte ? "RTE" : student.Track?.ToString() ?? "Not recorded";
			result.Rows.Add(row);
			result.ExportSubjects.Add(subject);
		}
		return result;
	}

	internal async Task<List<StudentRecordReportSubject>> GetVisibleSubjectsAsync(StudentRecordReportInput input, Guid[] studentIds)
	{
		var cohort = await GetCohortAsync(input);
		var rows = await AsyncExecuter.ToListAsync(cohort.Where(row => Enumerable.Contains(studentIds, row.Student.Id))
			.Select(row => new ReportRow
			{
				StudentId = row.Student.Id, SourceId = row.SourceId, ProfileYearId = row.Student.AcademicYearId,
				StandardId = row.Enrollment.StandardId, DivisionId = row.Enrollment.DivisionId, ActivatedAt = row.ActivatedAt,
				AdmissionSourceId = row.AdmissionSourceId, Track = row.Track, Direct = row.Direct
			}));
		return rows.Select(Subject).ToList();
	}

	private Task<IQueryable<AdmissionPlacement>> GetCohortAsync(StudentRecordReportInput input) =>
		input.ReportType == StudentOperationalReportTypes.NewAdmissions ? GetNewAdmissionsAsync(input) : GetCategoryAsync(input);

	private async Task<IQueryable<AdmissionPlacement>> GetNewAdmissionsAsync(StudentRecordReportInput input)
	{
		var yearId = input.AcademicYearId!.Value;
		var (start, end) = AdmissionReportCriteria.LocalWindow(new AdmissionReportInput { From = input.AdmissionFrom, To = input.AdmissionTo });
		var students = await directory.GetPopulationAsync(new() { Population = "All" });
		var scopedEnrollments = await enrollmentScope.FilterReportScopeAsync(await enrollmentScope.GetQueryableAsync(), input);
		var sources = await FreshApplicationsAsync();
		var tenantOfferings = (await offerings.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		var types = (input.ListFilters?.AdmissionTypes ?? []).Select(Enum.Parse<AdmissionTrack>).ToArray();
		var scopedApplications = await applicationScope.GetScopedApplicationsAsync();
		var cases = StudentOnboardingAppService.ApplyCaseScope((await onboardingCases.GetQueryableAsync())
			.Where(item => item.TenantId == CurrentTenant.Id && item.AcademicYearId == yearId &&
				item.Status != StudentOnboardingStatus.Cancelled && !item.IsHistoricalBackfill), await userScopes.GetCurrentUserScopeAsync());
		var events = (await onboardingEvents.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id && item.EventType == "Activated");
		return from enrollment in scopedEnrollments
			join student in students on enrollment.StudentId equals student.Id
			join setup in cases on enrollment.OnboardingCaseId equals (Guid?)setup.Id
			join application in sources on setup.ApplicationId equals application.Id
			join offering in tenantOfferings on application.AdmissionOfferingId equals offering.Id
			let activatedAt = events.Where(item => item.OnboardingCaseId == setup.Id).Select(item => (DateTime?)item.CreationTime).Min()
			where enrollment.AcademicYearId == yearId && setup.StudentEnrollmentId == enrollment.Id &&
				setup.StudentId == student.Id && setup.OfferingId == application.AdmissionOfferingId &&
				application.OnboardingCaseId == setup.Id && application.StudentId == student.Id &&
				scopedApplications.Any(item => item.Id == application.Id) &&
				(types.Length == 0 || Enumerable.Contains(types, offering.Track)) &&
				activatedAt >= start && activatedAt < end
			select new AdmissionPlacement
			{
				Student = student, Enrollment = enrollment, SourceId = enrollment.Id, AdmissionSourceId = setup.Id,
				ActivatedAt = activatedAt, Direct = application.InquiryId == null, Track = offering.Track
			};
	}

	private async Task<IQueryable<AdmissionPlacement>> GetCategoryAsync(StudentRecordReportInput input)
	{
		var cohort = await population.GetActivePlacementsAsync(input);
		var tenantEnrollments = (await enrollments.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		var tenantYears = (await years.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		var tenantOfferings = (await offerings.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		var tenantCycles = (await cycles.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		var setupCases = (await onboardingCases.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id && item.Status != StudentOnboardingStatus.Cancelled);
		var applications = await FreshApplicationsAsync();
		var scopedApplications = await applicationScope.GetScopedApplicationsAsync();

		var existingEnrollments = from enrollment in tenantEnrollments
			join year in tenantYears on enrollment.AcademicYearId equals year.Id
			select new { enrollment.Id, enrollment.StudentId, enrollment.CreationTime, year.StartDate };
		var sources = from application in applications
			join offering in tenantOfferings on application.AdmissionOfferingId equals offering.Id
			join cycle in tenantCycles on application.AdmissionCycleId equals cycle.Id
			join setup in setupCases on application.OnboardingCaseId equals (Guid?)setup.Id into linkedCases
			from setup in linkedCases.DefaultIfEmpty()
			let studentId = application.StudentId ?? application.EnrolledStudentId
			let admissionEnrollmentId = application.StudentEnrollmentId ?? (setup != null && setup.ApplicationId == application.Id &&
				setup.StudentId == application.StudentId && setup.OfferingId == offering.Id && setup.AcademicYearId == cycle.AcademicYearId
				? setup.StudentEnrollmentId : null)
			where offering.AdmissionCycleId == cycle.Id && scopedApplications.Any(item => item.Id == application.Id) &&
				tenantEnrollments.Any(item => item.Id == admissionEnrollmentId && item.StudentId == studentId && item.AcademicYearId == cycle.AcademicYearId)
			select new
			{
				application.Id,
				RecordedAt = application.FinalizedAt ?? application.DecisionAt ?? application.CreationTime,
				StudentId = studentId,
				EnrollmentId = admissionEnrollmentId
			};
		var matched = from member in cohort
			let firstEnrollment = existingEnrollments.Where(item => item.StudentId == member.Student.Id)
				.OrderBy(item => item.StartDate).ThenBy(item => item.CreationTime).ThenBy(item => item.Id)
				.Select(item => (Guid?)item.Id).FirstOrDefault()
			let originalSourceId = sources.Where(item => item.StudentId == member.Student.Id && item.EnrollmentId.HasValue && item.EnrollmentId == firstEnrollment)
				.OrderBy(item => item.RecordedAt).ThenBy(item => item.Id).Select(item => (Guid?)item.Id).FirstOrDefault()
			let track = tenantOfferings.Where(offering => applications.Any(item => item.Id == originalSourceId && item.AdmissionOfferingId == offering.Id))
				.Select(offering => (AdmissionTrack?)offering.Track).FirstOrDefault()
			select new AdmissionPlacement
			{
				Student = member.Student, Enrollment = member.Enrollment, SourceId = member.Enrollment.Id,
				AdmissionSourceId = originalSourceId, Track = track
			};
		if (input.ListFilters?.AdmissionTypes is { } types)
		{
			if (types.Length == 0) return matched;
			var includeMissing = types.Contains("NotRecorded");
			var selected = types.Where(type => type != "NotRecorded").Select(Enum.Parse<AdmissionTrack>).ToArray();
			return matched.Where(row => row.Track.HasValue ? Enumerable.Contains(selected, row.Track.Value) : includeMissing);
		}
		return input.AdmissionTrack switch
		{
			null => matched,
			"NotRecorded" => matched.Where(row => row.Track == null),
			_ => FilterTrack(matched, Enum.Parse<AdmissionTrack>(input.AdmissionTrack))
		};
	}

	private static IQueryable<AdmissionPlacement> FilterTrack(IQueryable<AdmissionPlacement> cohort, AdmissionTrack track) =>
		cohort.Where(row => row.Track == track);

	private async Task<IQueryable<AdmissionApplication>> FreshApplicationsAsync()
	{
		var returnHandoffs = (await returns.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		return (await applications.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id &&
			(item.Status == AdmissionApplicationStatus.AdmissionFinalized || item.Status == AdmissionApplicationStatus.Enrolled) &&
			!returnHandoffs.Any(handoff => handoff.AdmissionApplicationId == item.Id));
	}

	private async Task<IQueryable<ReportRow>> WithPlacementAsync(IQueryable<AdmissionPlacement> cohort, Guid yearId)
	{
		var roles = await access.GetDatabaseRoleNamesAsync();
		var selected = (await policies.ResolveAsync(yearId)).Policy;
		var visibleYears = new List<Guid>();
		var visibleWithoutYear = false;
		if (!selected.IsMasked("Identity", roles))
		{
			var profileYears = await AsyncExecuter.ToListAsync(cohort.Select(row => row.Student.AcademicYearId).Distinct());
			foreach (var profileYear in profileYears)
			{
				if (profileYear != yearId && (await policies.ResolveAsync(profileYear)).Policy.IsMasked("Identity", roles)) continue;
				if (profileYear is { } year) visibleYears.Add(year);
				else visibleWithoutYear = true;
			}
		}
		var identityYears = visibleYears.ToArray();
		var classes = (await standards.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id &&
			item.EducationMediumStage.TenantId == CurrentTenant.Id && item.EducationMediumStage.EducationMedium.TenantId == CurrentTenant.Id &&
			item.EducationMediumStage.EducationMedium.EducationBoard.TenantId == CurrentTenant.Id &&
			item.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId == yearId)
			.Select(item => new
			{
				Id = (Guid?)item.Id, item.Name, ClassOrder = (int?)item.SortOrder, StageOrder = (int?)item.EducationMediumStage.SortOrder,
				Medium = item.EducationMediumStage.EducationMedium.Name,
				Board = (EducationBoardType?)item.EducationMediumStage.EducationMedium.EducationBoard.Type
			});
		var divisionOptions = (await divisions.GetQueryableAsync()).Where(item => item.TenantId == CurrentTenant.Id);
		return from member in cohort
			join schoolClass in classes on member.Enrollment.StandardId equals schoolClass.Id into matchedClasses
			from schoolClass in matchedClasses.DefaultIfEmpty()
			join division in divisionOptions on new { member.Enrollment.StandardId, member.Enrollment.DivisionId }
				equals new { StandardId = (Guid?)division.StandardId, DivisionId = (Guid?)division.Id } into matchedDivisions
			from division in matchedDivisions.DefaultIfEmpty()
			let student = member.Student
			let year = student.AcademicYearId
			let visible = year.HasValue ? Enumerable.Contains(identityYears, year.Value) : visibleWithoutYear
			select new ReportRow
			{
				StudentId = student.Id, SourceId = member.SourceId, ProfileYearId = year,
				AdmissionSourceId = member.AdmissionSourceId, ActivatedAt = member.ActivatedAt, Track = member.Track, Direct = member.Direct,
				Name = visible ? ((student.FirstName ?? "") + " " + (student.MiddleName ?? "") + " " + (student.LastName ?? "")).Replace("  ", " ").Trim() : null,
				GrNumber = visible ? (student.GrNumber != null && student.GrNumber.Trim() != "" ? student.GrNumber :
					student.GrNo.HasValue ? student.GrNo.Value.ToString() : null) : null,
				StandardId = member.Enrollment.StandardId, DivisionId = member.Enrollment.DivisionId,
				Board = schoolClass.Board, Medium = schoolClass.Medium, Class = schoolClass.Name,
				StageOrder = schoolClass.StageOrder, ClassOrder = schoolClass.ClassOrder,
				Division = division == null ? null : division.Name, DivisionOrder = division == null ? null : division.SortOrder
			};
	}

	private static StudentRecordReportSubject Subject(ReportRow row) => new(row.StudentId, row.SourceId, row.ProfileYearId,
		row.ActivatedAt is { } at ? AdmissionReportCriteria.LocalDate(at) : null, row.StandardId, row.DivisionId)
	{
		AdmissionSourceId = row.AdmissionSourceId,
		AdmissionEvidence = row.ActivatedAt.HasValue ? (row.Direct ? "DirectRegistration" : "Inquiry") : row.Track?.ToString()
	};

	private sealed class AdmissionPlacement
	{
		public required Student Student { get; init; }
		public required StudentEnrollment Enrollment { get; init; }
		public Guid SourceId { get; init; }
		public Guid? AdmissionSourceId { get; init; }
		public DateTime? ActivatedAt { get; init; }
		public AdmissionTrack? Track { get; init; }
		public bool Direct { get; init; }
	}

	private sealed class ReportRow
	{
		public Guid StudentId { get; init; }
		public Guid SourceId { get; init; }
		public Guid? AdmissionSourceId { get; init; }
		public Guid? ProfileYearId { get; init; }
		public DateTime? ActivatedAt { get; init; }
		public AdmissionTrack? Track { get; init; }
		public bool Direct { get; init; }
		public string? Name { get; init; }
		public string? GrNumber { get; init; }
		public Guid? StandardId { get; init; }
		public Guid? DivisionId { get; init; }
		public EducationBoardType? Board { get; init; }
		public string? Medium { get; init; }
		public string? Class { get; init; }
		public int? StageOrder { get; init; }
		public int? ClassOrder { get; init; }
		public string? Division { get; init; }
		public int? DivisionOrder { get; init; }
	}
}
