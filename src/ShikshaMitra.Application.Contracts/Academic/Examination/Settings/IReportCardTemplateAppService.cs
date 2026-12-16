using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Academic.Examination.Settings;

public interface IReportCardTemplateAppService : IApplicationService
{
	Task<ReportCardTemplateDto> GetAsync(Guid standardId);
	Task<ReportCardTemplateDto> SaveDraftAsync(Guid standardId, SaveReportCardTemplateDraftInput input);
	Task<ReportCardTemplateDto> ActivateAsync(Guid standardId, ActivateReportCardTemplateInput input);
}

public record ReportCardTemplateGroupDto(string Label, IReadOnlyList<Guid> SubjectIds);

public record SaveReportCardTemplateDraftInput([StringLength(40)] string? ConcurrencyStamp,
	[Required] IReadOnlyList<ReportCardTemplateGroupDto> Groups);

public record ActivateReportCardTemplateInput([Required, StringLength(40)] string ConcurrencyStamp);

public record ReportCardTemplateSubjectDto(Guid Id, string Name, string Color);

public record ReportCardTemplateRevisionDto(Guid Id, int Number, DateTime ActivatedAt, Guid ActivatedById,
	IReadOnlyList<ReportCardTemplateGroupDto> Groups);

public record ReportCardTemplateDto(Guid StandardId, string? ConcurrencyStamp, bool HasUnactivatedChanges,
	IReadOnlyList<ReportCardTemplateGroupDto> DraftGroups, ReportCardTemplateRevisionDto? ActiveRevision,
	IReadOnlyList<ReportCardTemplateSubjectDto> AvailableSubjects, bool CanManage);
