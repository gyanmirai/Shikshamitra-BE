using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.EducationBoards;
using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.TenantSettings.AcademicSetups;

public class EfCoreEducationBoardRepository(IDbContextProvider<ShikshaMitraDbContext> dbContextProvider)
	: EfCoreRepository<ShikshaMitraDbContext, EducationBoard, Guid>(dbContextProvider),
		IEducationBoardRepository
{
	public async Task<EducationBoard?> FindByNameAsync(EducationBoardType educationBoardType)
	{
		DbSet<EducationBoard> dbSet = await GetDbSetAsync();
		return await dbSet.FirstOrDefaultAsync(academicYear => academicYear.Type == educationBoardType);
	}

	public async Task<EducationBoard?> FindByNameAndAcademicYearIdAsync(EducationBoardType educationBoardType, Guid academicYearId)
	{
		DbSet<EducationBoard> dbSet = await GetDbSetAsync();
		return await dbSet.FirstOrDefaultAsync(academicYear => academicYear.Type == educationBoardType && academicYear.AcademicYearId == academicYearId);
	}

	public async Task<IReadOnlyList<EducationBoardUsage>> GetUsagesAsync(Guid id, Guid tenantId)
	{
		var db = await GetDbContextAsync();
		// Attendance policy writes serialize board IDs as canonical GUID strings.
		var policyBoard = $"\"boardId\":\"{id:D}\"";
		var counts = await db.EducationBoards.AsNoTracking()
			.Where(board => board.Id == id && board.TenantId == tenantId)
			.Select(board => new
			{
				EducationMediums = db.EducationMediums.Count(x => x.EducationBoardId == board.Id && x.TenantId == tenantId),
				Students = db.Students.Count(x => x.AcademicBoardId == board.Id && x.TenantId == tenantId),
				AdmissionOfferings = db.AdmissionOfferings.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				StudentOnboardingCases = db.StudentOnboardingCases.Count(x => x.IntendedBoardId == board.Id && x.TenantId == tenantId),
				AttendancePolicies = db.StudentAttendanceConfigurations.Count(x => x.TenantId == tenantId &&
					(x.DraftPolicyJson.Contains(policyBoard) || db.StudentAttendancePolicyVersions.Any(version =>
						version.TenantId == tenantId && version.ConfigurationId == x.Id &&
						version.VersionNumber == x.PublishedVersionNumber && version.PolicyJson.Contains(policyBoard)))),
				FeeStructureMetadatas = db.FeeStructureMetadatas.Count(x => x.AcademicBoardId == board.Id && x.TenantId == tenantId),
				PaymentTerms = db.PaymentTerms.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				ReceiptBooks = db.ReceiptBooks.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				FinanceFeeAccounts = db.FinanceFeeAccounts.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				FeePaymentReceipts = db.FeePaymentReceipts.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				FeeAdjustmentRequests = db.FeeAdjustmentRequests.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				ConcessionRequests = db.ConcessionRequests.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				ChargeRequests = db.ChargeRequests.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				Charges = db.Charges.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				SchoolIdentityProfiles = db.SchoolIdentityProfiles.Count(x => x.EducationBoardId == board.Id && x.TenantId == tenantId),
				SchoolIdentityAssets = db.SchoolIdentityAssets.Count(x => x.EducationBoardId == board.Id && x.TenantId == tenantId),
				UserScopeAssignments = db.UserScopeAssignments.Count(x => x.EducationBoardId == board.Id && x.TenantId == tenantId),
				EducationBoardPermissions = db.EducationBoardPermissions.Count(x => x.EducationBoardId == board.Id && x.TenantId == tenantId),
				ClassTeachers = db.ClassTeachers.Count(x => x.EducationBoardId == board.Id && x.TenantId == tenantId),
				HomeworkAssignments = db.HomeworkAssignments.Count(x => x.EducationBoardId == board.Id && x.TenantId == tenantId),
				Assignments = db.Assignments.Count(x => x.EducationBoardId == board.Id && x.TenantId == tenantId),
				QuestionBankItems = db.QuestionBankItems.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				NotificationRules = db.NotificationRules.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				SchoolCpdPeriods = db.SchoolCpdPeriods.Count(x => x.BoardId == board.Id && x.TenantId == tenantId),
				BookIssues = db.BookIssues.Count(x => x.BorrowerBoardId == board.Id && x.TenantId == tenantId),
				BookReservations = db.BookReservations.Count(x => x.BorrowerBoardId == board.Id && x.TenantId == tenantId),
			}).SingleAsync(GetCancellationToken());

		var assessmentUsages = await CountAdmissionAssessmentUsagesAsync(db, id, tenantId);

		EducationBoardUsage[] usages =
		[
			new("Mediums of instruction", counts.EducationMediums),
			new("Student records", counts.Students),
			new("Admission offerings", counts.AdmissionOfferings),
			new("Admission assessment stages", assessmentUsages),
			new("Student onboarding cases", counts.StudentOnboardingCases),
			new("Student attendance policies", counts.AttendancePolicies),
			new("Fee structures", counts.FeeStructureMetadatas),
			new("Payment terms", counts.PaymentTerms),
			new("Receipt books", counts.ReceiptBooks),
			new("Fee accounts", counts.FinanceFeeAccounts),
			new("Fee receipts", counts.FeePaymentReceipts),
			new("Fee adjustment requests", counts.FeeAdjustmentRequests),
			new("Concession requests", counts.ConcessionRequests),
			new("Charge requests", counts.ChargeRequests),
			new("Student charges", counts.Charges),
			new("School identity profiles", counts.SchoolIdentityProfiles),
			new("School identity assets", counts.SchoolIdentityAssets),
			new("User scope assignments", counts.UserScopeAssignments),
			new("Board permissions", counts.EducationBoardPermissions),
			new("Class teacher assignments", counts.ClassTeachers),
			new("Homework", counts.HomeworkAssignments),
			new("Assignments", counts.Assignments),
			new("Question bank items", counts.QuestionBankItems),
			new("Notification rules", counts.NotificationRules),
			new("Staff development periods", counts.SchoolCpdPeriods),
			new("Library loans", counts.BookIssues),
			new("Library reservations", counts.BookReservations),
		];
		return usages.Where(usage => usage.Count > 0).ToArray();
	}

	private async Task<int> CountAdmissionAssessmentUsagesAsync(ShikshaMitraDbContext db, Guid id, Guid tenantId)
	{
		var boardIdText = id.ToString("D");
		var candidates = await (
			from stage in db.AdmissionWorkflowStageDefinitions
			join workflow in db.AdmissionWorkflowDefinitions on stage.WorkflowDefinitionId equals workflow.Id
			where workflow.TenantId == tenantId && workflow.Status != AdmissionWorkflowStatus.Archived
				&& workflow.Status != AdmissionWorkflowStatus.Superseded
				&& stage.StageType == AdmissionWorkflowStageType.Assessment
				&& stage.ConfigurationJson != null && stage.ConfigurationJson.ToLower().Contains(boardIdText)
			select stage.ConfigurationJson).ToListAsync(GetCancellationToken());

		return candidates.Count(json =>
			AdmissionAssessmentPolicy.Read(json)?.ClassProfiles?.Any(profile => profile?.BoardId == id) == true);
	}
}
