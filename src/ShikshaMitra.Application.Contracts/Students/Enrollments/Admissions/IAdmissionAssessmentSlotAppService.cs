using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public interface IAdmissionAssessmentSlotAppService : IApplicationService
{
	Task<PagedResultDto<AdmissionAssessmentSlotDto>> GetSlotsAsync(AdmissionAssessmentSlotListInput input);
	Task<AdmissionAssessmentSlotDto> CreateSlotAsync(AdmissionAssessmentSlotInput input);
	Task<AdmissionAssessmentSlotDto> UpdateSlotAsync(Guid id, AdmissionAssessmentSlotInput input);
	Task<AdmissionAssessmentSessionPreviewDto> PreviewAssignmentAsync(AdmissionAssessmentSlotAssignmentPreviewInput input);
	Task<AdmissionAssessmentSessionConfirmationDto> ConfirmAssignmentAsync(AdmissionAssessmentSlotAssignmentConfirmInput input);
}
