using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public class AdmissionRegistrationAgeReader(
	IRepository<AdmissionOffering, Guid> offeringRepository,
	IRepository<AdmissionCycle, Guid> cycleRepository,
	IRepository<Standard, Guid> standardRepository,
	IRepository<AcademicYear, Guid> yearRepository,
	IAsyncQueryableExecuter asyncExecuter,
	ICurrentTenant currentTenant) : ITransientDependency
{
	internal async Task<(DateOnly? AcademicYearStartDate, int? MinimumAgeYears)> ReadAsync(AdmissionApplication application)
	{
		var tenantId = currentTenant.Id;
		if (!tenantId.HasValue || application.TenantId != tenantId) return default;
		var offerings = await offeringRepository.GetQueryableAsync();
		var cycles = await cycleRepository.GetQueryableAsync();
		var standards = await standardRepository.GetQueryableAsync();
		var years = await yearRepository.GetQueryableAsync();
		var age = await asyncExecuter.FirstOrDefaultAsync(
			from offering in offerings
			join cycle in cycles on offering.AdmissionCycleId equals cycle.Id
			join standard in standards on offering.StandardId equals standard.Id
			join year in years on cycle.AcademicYearId equals year.Id
			where offering.Id == application.AdmissionOfferingId && cycle.Id == application.AdmissionCycleId &&
				offering.TenantId == tenantId && cycle.TenantId == tenantId && standard.TenantId == tenantId && year.TenantId == tenantId
			select new { year.StartDate, standard.AgeLowerLimit });
		return age == null ? default : (DateOnly.FromDateTime(age.StartDate), age.AgeLowerLimit > 0 ? age.AgeLowerLimit : null);
	}
}
