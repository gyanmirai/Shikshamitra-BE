using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportAcademicScope(
	IReadOnlyRepository<AcademicYear, Guid> years,
	IReadOnlyRepository<EducationBoard, Guid> boards,
	IReadOnlyRepository<EducationMedium, Guid> media,
	StudentScopeAccessService studentScope,
	ICurrentTenant tenant,
	IAsyncQueryableExecuter queries) : ITransportAcademicScope, ITransientDependency
{
	public async Task<AcademicYear> EnsureAsync(Guid academicYearId, string operation, bool writing = false)
	{
		var year = await RequireTenantYearAsync(academicYearId);
		await studentScope.EnsureSettingsScopeAsync(academicYearId, writing, operation);
		return year;
	}

	internal async Task<AcademicYear> RequireTenantYearAsync(Guid academicYearId)
	{
		if (tenant.Id is not { } tenantId || academicYearId == Guid.Empty)
			throw Invalid("academicYearId");
		var year = await years.FindAsync(academicYearId);
		if (year == null || year.TenantId != tenantId)
			throw Invalid("academicYearId");
		return year;
	}

	public async Task<Guid> ResolveYearIdAsync(Guid? academicYearId, Guid academicMediumId = default)
	{
		var requestedYear = academicYearId.GetValueOrDefault();
		if (academicMediumId == Guid.Empty)
		{
			if (requestedYear == Guid.Empty) throw Invalid("academicYearId");
			return requestedYear;
		}
		if (tenant.Id is not { } tenantId) throw Invalid("academicMediumId");
		var mediumQuery = await media.GetQueryableAsync();
		var boardQuery = await boards.GetQueryableAsync();
		var legacyYear = await queries.FirstOrDefaultAsync(
			from medium in mediumQuery
			join board in boardQuery on medium.EducationBoardId equals board.Id
			where medium.TenantId == tenantId && board.TenantId == tenantId && medium.Id == academicMediumId
			select (Guid?)board.AcademicYearId);
		if (legacyYear is not { } yearId || (requestedYear != Guid.Empty && requestedYear != yearId))
			throw Invalid("academicMediumId");
		return yearId;
	}

	public async Task<Guid[]> GetMediumIdsAsync(Guid academicYearId)
	{
		if (tenant.Id is not { } tenantId) throw Invalid("academicYearId");
		var mediumQuery = await media.GetQueryableAsync();
		var boardQuery = await boards.GetQueryableAsync();
		return (await queries.ToListAsync(
			from medium in mediumQuery
			join board in boardQuery on medium.EducationBoardId equals board.Id
			where medium.TenantId == tenantId && board.TenantId == tenantId && board.AcademicYearId == academicYearId
			select medium.Id)).ToArray();
	}

	private static BusinessException Invalid(string field) =>
		new BusinessException(TransportFareRuleErrorCodes.Invalid).WithData("Field", field);
}
