using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using Volo.Abp.Application.Services;
using Volo.Abp.Uow;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.Admissions;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionApplicationNumberingAppService(AdmissionApplicationNumberingService service)
	: ApplicationService, IAdmissionApplicationNumberingAppService
{
	[Authorize(Permissions.View)]
	public Task<AdmissionApplicationNumberingDto> GetAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application,
		AdmissionNumberingScope? scope = null, EducationBoardType? boardType = null, Guid? academicYearId = null) => service.GetAsync(kind, scope, boardType, academicYearId);
	[Authorize(Permissions.View)]
	public Task<List<AdmissionApplicationNumberingHistoryDto>> GetHistoryAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application) => service.GetHistoryAsync(kind);
	[Authorize(Permissions.Add)]
	[UnitOfWork(isTransactional: true)]
	public virtual Task<AdmissionApplicationNumberingDto> SaveAsync(SaveAdmissionApplicationNumberingDto input) => service.SaveAsync(input);
	[Authorize(Permissions.View)]
	[UnitOfWork(isTransactional: true)]
	public virtual Task<AdmissionApplicationNumberPreviewDto> PreviewAsync(PreviewAdmissionApplicationNumberingDto input) => service.PreviewAsync(input);
}
