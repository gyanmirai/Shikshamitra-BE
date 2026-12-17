using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.HR.Dashboard;

namespace ShikshaMitra.HR.ProfessionalManagement;

public record SaveRubricInput(string Name, AppraisalCriterion[] Criteria);
public record AppraisalRubricDto(Guid Id, string Name, AppraisalCriterion[] Criteria);
public record AppraisalDeadlineDto(Guid AcademicYearId, string Year, int Overdue, int DueSoon, DateOnly NextDate);
public record AppraisalBreakdownDto(string Name, int Total, int Completed, int Overdue, int Disputed, decimal? Average);
public record CompetencyDto(string Name, int Reviews, decimal Average);
public record AppraisalYearReportDto(string Year, AppraisalBreakdownDto Summary,
	AppraisalBreakdownDto[] Departments, AppraisalBreakdownDto[] Cycles, CompetencyDto[] Competencies,
	int Plans, int CompletedPlans, long? VerifiedCpdMinutes);

public partial interface IAppraisalAppService
{
	Task<IReadOnlyList<AppraisalRubricDto>> GetRubricsAsync();
	Task<AppraisalRubricDto> SaveRubricAsync(SaveRubricInput input);
	Task ArchiveRubricAsync(Guid id);
	Task<IReadOnlyList<AppraisalDeadlineDto>> GetDeadlinesAsync();
	Task<HRDashboardAppraisalDto> GetDashboardAsync();
	Task<IReadOnlyList<AppraisalYearReportDto>> GetInsightsAsync(Guid academicYearId);
}
