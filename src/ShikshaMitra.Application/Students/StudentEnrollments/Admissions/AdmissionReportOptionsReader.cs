using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public class AdmissionReportOptionsReader(AdmissionReportAuthority authority,
	AdmissionApplicationScopeAccessService applicationScope, AdmissionInquiryScopeAccessService inquiryScope,
	StudentScopeAccessService studentScope, StudentJourneyActorReader actorReader, AdmissionReportInquiryReader inquiryReader,
	AdmissionReportApplicationReader applicationReader,
	IRepository<AcademicYear, Guid> years, IRepository<AdmissionCycle, Guid> cycles,
	IRepository<EducationBoard, Guid> boards, IRepository<EducationMedium, Guid> mediums, IRepository<Standard, Guid> standards)
	: ApplicationService, ITransientDependency
{
	public async Task<AdmissionReportOptionsDto> ReadAsync(Guid academicYearId)
	{
		var (types, sections) = await authority.OptionsAsync();
		var result = new AdmissionReportOptionsDto
		{
			ReportTypes = types, DocumentSections = sections, CanGenerate = types.Count > 0 && await authority.CanGenerateAsync()
		};
		if (types.Count == 0) return result;

		await studentScope.EnsureCanAccessAcademicYearAsync(academicYearId, "AdmissionReports");
		result.AcademicYearName = (await years.FindAsync(year => year.Id == academicYearId && year.TenantId == CurrentTenant.Id))?.Name;

		var yearCycles = (await cycles.GetQueryableAsync()).Where(cycle =>
			cycle.TenantId == CurrentTenant.Id && cycle.AcademicYearId == academicYearId);
		var offerings = (await applicationScope.GetScopedOfferingsAsync())
			.Where(offering => yearCycles.Any(cycle => cycle.Id == offering.AdmissionCycleId));
		var inquiryAllowed = types.Contains("Inquiry");
		var scopedInquiries = inquiryAllowed ? (await inquiryScope.GetScopedQueryAsync())
			.Where(inquiry => yearCycles.Any(cycle => cycle.Id == inquiry.AdmissionCycleId)) : null;
		var visibleCycles = scopedInquiries == null
			? yearCycles.Where(cycle => offerings.Any(offering => offering.AdmissionCycleId == cycle.Id))
			: yearCycles.Where(cycle => offerings.Any(offering => offering.AdmissionCycleId == cycle.Id) ||
				scopedInquiries.Any(inquiry => inquiry.AdmissionCycleId == cycle.Id));
		result.Cycles = await AsyncExecuter.ToListAsync(visibleCycles.OrderBy(cycle => cycle.Name).ThenBy(cycle => cycle.Id)
			.Select(cycle => new AdmissionReportOptionDto(cycle.Id, cycle.Name)));

		var offeringRows = await AsyncExecuter.ToListAsync(offerings.OrderBy(offering => offering.Name).ThenBy(offering => offering.Id));
		var boardIds = offeringRows.Select(offering => offering.BoardId).Distinct().ToArray();
		var mediumIds = offeringRows.Select(offering => offering.MediumId).Distinct().ToArray();
		var classIds = offeringRows.Select(offering => offering.StandardId).Distinct().ToArray();
		var boardNames = (await boards.GetListAsync(board => Enumerable.Contains(boardIds, board.Id))).ToDictionary(board => board.Id, board => board.Name);
		var mediumNames = (await mediums.GetListAsync(medium => Enumerable.Contains(mediumIds, medium.Id))).ToDictionary(medium => medium.Id, medium => medium.Name);
		var classNames = (await standards.GetListAsync(standard => Enumerable.Contains(classIds, standard.Id))).ToDictionary(standard => standard.Id, standard => standard.Name);
		result.Offerings = offeringRows.Select(offering => new AdmissionReportOfferingOptionDto(offering.Id,
			offering.Name, offering.AdmissionCycleId, offering.BoardId, offering.MediumId, offering.StandardId,
			(int)offering.Track, boardNames.GetValueOrDefault(offering.BoardId), mediumNames.GetValueOrDefault(offering.MediumId),
			classNames.GetValueOrDefault(offering.StandardId))).ToList();

		if (scopedInquiries != null)
		{
			(result.InquiryHandlers, result.FollowUpActors) = await inquiryReader.ReadActorOptionsAsync(scopedInquiries);
			var ids = await AsyncExecuter.ToListAsync(scopedInquiries.Where(inquiry => inquiry.AssignedCounsellorId.HasValue)
				.Select(inquiry => inquiry.AssignedCounsellorId).Distinct());
			result.Counsellors = (await actorReader.ReadAsync(ids, includeUserNameFallback: false)).Select(actor => new AdmissionReportOptionDto(actor.Key, actor.Value))
				.OrderBy(actor => actor.Name, StringComparer.OrdinalIgnoreCase).ThenBy(actor => actor.Id).ToList();
		}
		if (types.Contains("Applications"))
			result.ApplicationStages = await applicationReader.ReadStageOptionsAsync(academicYearId);
		return result;
	}
}
