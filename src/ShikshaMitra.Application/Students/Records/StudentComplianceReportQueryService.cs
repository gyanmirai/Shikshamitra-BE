using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Compliance;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
public class StudentComplianceReportQueryService(StudentDirectoryQueryService directory,
	IRepository<StudentIdentityCompliance, Guid> compliance, StudentRecordsPolicyResolver policies,
	StudentRecordsAccessService access, StudentRecordReportAuthority authority) : ApplicationService, ITransientDependency
{
	internal static bool IsComplianceReport(string type) => type is "UdiseBaseline" or "GujaratCompliance" or "IdentityExceptions" or "EligibilityTracking";

	public async Task<StudentRecordReportPreviewDto> GenerateAsync(StudentRecordReportInput input)
	{
		var (query, identityHidden, complianceHidden) = await GetRowsAsync(input);
		var total = await AsyncExecuter.CountAsync(query);
		var enhanced = input.ListFilters != null;
		var page = await AsyncExecuter.ToListAsync(query.OrderBy(row => row.StudentId).Skip(input.SkipCount).Take(input.MaxResultCount));
		return new()
		{
			AsOf = new DateTimeOffset(Clock.Now.ToUniversalTime()), TotalCount = total,
			Columns = StudentComplianceReportProjection.Columns(input.ReportType, enhanced),
			Rows = page.Select(row => StudentComplianceReportProjection.Project(row, input.ReportType, identityHidden, complianceHidden, enhanced)).ToList(),
			Summary = enhanced ? await ReadSummaryAsync(input.ReportType, query, total, complianceHidden) : null,
			ExportSubjects = enhanced ? page.Select(row => new StudentRecordReportSubject(row.StudentId, row.StudentId, row.ProfileYearId,
				StandardId: row.StandardId, DivisionId: row.DivisionId)).ToList() : null
		};
	}

	internal async Task<List<StudentRecordReportSubject>> GetVisibleSubjectsAsync(StudentRecordReportInput input, Guid[] studentIds)
	{
		var (rows, _, _) = await GetRowsAsync(input);
		return await AsyncExecuter.ToListAsync(rows.Where(row => Enumerable.Contains(studentIds, row.StudentId))
			.Select(row => new StudentRecordReportSubject(row.StudentId, row.StudentId, row.ProfileYearId, null, row.StandardId, row.DivisionId)));
	}

	private async Task<(IQueryable<StudentComplianceReportRow> Rows, bool IdentityHidden, bool ComplianceHidden)> GetRowsAsync(StudentRecordReportInput input)
	{
		await authority.EnsureAsync(input.ReportType);
		if (!input.AcademicYearId.HasValue || input.AcademicYearId == Guid.Empty ||
			input.SkipCount < 0 || input.MaxResultCount is < 1 or > 100 || input.Status != null ||
			new[] { input.BoardId, input.MediumId, input.StandardId, input.DivisionId, input.StudentId }.Any(id => id == Guid.Empty))
			throw new BusinessException("Students:Records:InvalidReport");
		var policy = (await policies.ResolveAsync(input.AcademicYearId)).Policy;
		var roles = await access.GetDatabaseRoleNamesAsync();
		var identityHidden = StudentRecordVisibility.IsMasked(policy, "general", roles);
		var trackingHidden = StudentRecordVisibility.IsMasked(policy, "additional", roles);
		var complianceHidden = input.ReportType == "EligibilityTracking" ? trackingHidden : identityHidden;
		if (complianceHidden && (input.ReportType == "IdentityExceptions" || StudentComplianceReportFilters.HasSensitiveFilters(input.ListFilters)))
			throw new BusinessException("Students:Records:RestrictedFields");
		var filters = input.ListFilters;
		var boardIds = StudentListReportCriteria.Selected(filters?.BoardIds, input.BoardId);
		var mediumIds = StudentListReportCriteria.Selected(filters?.MediumIds, input.MediumId);
		var standardIds = StudentListReportCriteria.Selected(filters?.StandardIds, input.StandardId);
		var divisionIds = StudentListReportCriteria.Selected(filters?.DivisionIds, input.DivisionId);
		var students = await directory.GetPopulationAsync(new()
		{
			AcademicYearId = input.AcademicYearId, BoardId = filters == null ? input.BoardId : null, MediumId = filters == null ? input.MediumId : null,
			StandardId = filters == null ? input.StandardId : null, DivisionId = filters == null ? input.DivisionId : null, StudentId = input.StudentId,
			BoardIds = filters != null ? boardIds.ToList() : [], MediumIds = filters != null ? mediumIds.ToList() : [],
			StandardIds = filters != null ? standardIds.ToList() : [], DivisionIds = filters != null ? divisionIds.ToList() : [],
			Population = "Active"
		});
		students = students.Where(s => s.AcademicYearId == input.AcademicYearId &&
			(boardIds.Length == 0 || s.AcademicBoardId.HasValue && Enumerable.Contains(boardIds, s.AcademicBoardId.Value)) &&
			(mediumIds.Length == 0 || Enumerable.Contains(mediumIds, s.AcademicMediumId)) &&
			(standardIds.Length == 0 || s.StandardId.HasValue && Enumerable.Contains(standardIds, s.StandardId.Value)) &&
			(divisionIds.Length == 0 || s.DivisionId.HasValue && Enumerable.Contains(divisionIds, s.DivisionId.Value)));
		if (input.ReportType == "GujaratCompliance")
			students = students.Where(s => s.AcademicBoard != null && s.AcademicBoard.Type == EducationBoardType.GSEB);
		var records = (await compliance.GetQueryableAsync()).Where(c => c.TenantId == CurrentTenant.Id);
		var query = from s in students
			join c in records on s.Id equals c.StudentId into joined
			from c in joined.DefaultIfEmpty()
			select new { Student = s, Compliance = c };
		// Exception membership uses persisted statuses, never a client-computed eligibility decision.
		if (input.ReportType == "IdentityExceptions")
			query = query.Where(x => x.Compliance == null ||
				x.Compliance.AadhaarVerificationStatus != IdentityVerificationStatus.Verified ||
				x.Compliance.ApaarVerificationStatus != IdentityVerificationStatus.Verified ||
				x.Compliance.ApaarConsentStatus != ConsentStatus.Granted);
		var rows = query.Select(x => new StudentComplianceReportRow
			{
				StudentId = x.Student.Id, ProfileYearId = x.Student.AcademicYearId, StandardId = x.Student.StandardId, DivisionId = x.Student.DivisionId,
				Name = (x.Student.FirstName ?? "") + (filters != null && x.Student.MiddleName != null && x.Student.MiddleName != "" ? " " + x.Student.MiddleName : "") + " " + (x.Student.LastName ?? ""),
				GrNumber = x.Student.GrNumber, GrNo = x.Student.GrNo,
				Board = x.Student.AcademicBoard == null ? null : (EducationBoardType?)x.Student.AcademicBoard.Type,
				Medium = x.Student.AcademicMedium == null ? null : x.Student.AcademicMedium.Name,
				Class = x.Student.Standard == null ? null : x.Student.Standard.Name,
				Division = x.Student.Division == null ? null : x.Student.Division.Name,
				HasCompliance = x.Compliance != null,
				AadhaarLast4 = x.Compliance == null ? null : x.Compliance.AadhaarLast4,
				AadhaarStatus = x.Compliance == null ? IdentityVerificationStatus.NotProvided : x.Compliance.AadhaarVerificationStatus,
				ApaarId = x.Compliance == null ? null : x.Compliance.ApaarId,
				ApaarStatus = x.Compliance == null ? IdentityVerificationStatus.NotProvided : x.Compliance.ApaarVerificationStatus,
				Consent = x.Compliance == null ? ConsentStatus.NotAsked : x.Compliance.ApaarConsentStatus,
				Pen = x.Compliance == null ? null : x.Compliance.PenNumber,
				UdiseCode = x.Compliance == null ? null : x.Compliance.UdiseStudentCode,
				UdiseStatus = x.Compliance == null ? UdiseSyncStatus.NotReady : x.Compliance.UdiseSyncStatus,
				UdiseExported = x.Compliance == null ? null : x.Compliance.UdiseLastExportedAt,
				Rte = x.Compliance != null && x.Compliance.RteStatus,
				Scholarship = x.Compliance == null ? ScholarshipStatus.NotApplicable : x.Compliance.ScholarshipStatus,
				Scheme = x.Compliance == null ? null : x.Compliance.ScholarshipSchemeName,
				Application = x.Compliance == null ? null : x.Compliance.ScholarshipApplicationNo,
				CasteCertificate = x.Compliance == null ? null : x.Compliance.CasteCertificateNo,
				CasteStatus = x.Compliance == null ? IdentityVerificationStatus.NotProvided : x.Compliance.CasteCertificateVerifiedStatus
			});
		if (filters != null) rows = StudentComplianceReportFilters.Apply(rows, filters);
		return (rows, identityHidden, complianceHidden);
	}

	private async Task<Dictionary<string, int>> ReadSummaryAsync(string type, IQueryable<StudentComplianceReportRow> rows, int total, bool hidden)
	{
		var summary = new Dictionary<string, int> { [type == "IdentityExceptions" ? "Students With Issues" : type == "GujaratCompliance" ? "Total GSEB Students" : "Total Students"] = total };
		if (hidden) return summary;
		if (type == "EligibilityTracking")
		{
			var counts = await AsyncExecuter.FirstOrDefaultAsync(rows.GroupBy(_ => 1).Select(group => new
			{
				Rte = group.Count(row => row.HasCompliance && row.Rte),
				Applied = group.Count(row => row.HasCompliance && row.Scholarship == ScholarshipStatus.Applied),
				Approved = group.Count(row => row.HasCompliance && row.Scholarship == ScholarshipStatus.Approved),
				Disbursed = group.Count(row => row.HasCompliance && row.Scholarship == ScholarshipStatus.Disbursed),
				Rejected = group.Count(row => row.HasCompliance && row.Scholarship == ScholarshipStatus.Rejected),
				Pending = group.Count(row => row.HasCompliance && row.CasteStatus == IdentityVerificationStatus.Pending)
			}));
			summary["RTE Students"] = counts?.Rte ?? 0;
			summary["Scholarship Applied"] = counts?.Applied ?? 0;
			summary["Scholarship Approved"] = counts?.Approved ?? 0;
			summary["Scholarship Disbursed"] = counts?.Disbursed ?? 0;
			summary["Scholarship Rejected"] = counts?.Rejected ?? 0;
			summary["Certificate Verification Pending"] = counts?.Pending ?? 0;
			return summary;
		}
		if (type == "UdiseBaseline")
		{
			var counts = await AsyncExecuter.ToListAsync(rows.GroupBy(row => row.UdiseStatus).Select(group => new { Status = group.Key, Count = group.Count() }));
			foreach (var (status, label) in new[] { (UdiseSyncStatus.Ready, "Ready"), (UdiseSyncStatus.Exported, "Exported"), (UdiseSyncStatus.NotReady, "Not Ready"),
				(UdiseSyncStatus.NeedsCorrection, "Needs Correction"), (UdiseSyncStatus.Rejected, "Rejected") })
				summary[label] = counts.FirstOrDefault(row => row.Status == status)?.Count ?? 0;
			summary["Missing Compliance Records"] = await AsyncExecuter.CountAsync(rows.Where(row => !row.HasCompliance));
			return summary;
		}
		var identityCounts = await AsyncExecuter.FirstOrDefaultAsync(rows.GroupBy(_ => 1).Select(group => new
		{
			Missing = group.Count(row => !row.HasCompliance),
			Aadhaar = group.Count(row => row.AadhaarStatus != IdentityVerificationStatus.Verified),
			Apaar = group.Count(row => row.ApaarStatus != IdentityVerificationStatus.Verified),
			Consent = group.Count(row => row.Consent != ConsentStatus.Granted),
			Either = group.Count(row => row.AadhaarStatus != IdentityVerificationStatus.Verified || row.ApaarStatus != IdentityVerificationStatus.Verified)
		}));
		summary["Missing Compliance Records"] = identityCounts?.Missing ?? 0;
		if (type == "GujaratCompliance")
		{
			summary["Verified Aadhaar"] = total - (identityCounts?.Aadhaar ?? 0);
			summary["Verified APAAR"] = total - (identityCounts?.Apaar ?? 0);
			summary["Verification Issues"] = identityCounts?.Either ?? 0;
		}
		else
		{
			summary["Aadhaar Issues"] = identityCounts?.Aadhaar ?? 0;
			summary["APAAR Issues"] = identityCounts?.Apaar ?? 0;
			summary["Consent Issues"] = identityCounts?.Consent ?? 0;
			summary["Total Issues"] = summary.Values.Skip(1).Sum();
		}
		return summary;
	}
}
