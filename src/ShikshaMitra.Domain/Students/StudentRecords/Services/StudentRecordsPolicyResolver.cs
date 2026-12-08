using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.Students.StudentRecords;

public sealed record StudentRecordsPolicySnapshot(StudentRecordsPolicy Policy, Guid? VersionId, Guid? ScopeAcademicYearId, bool IsStarter, int VersionNumber = 0);

public class StudentRecordsPolicyResolver(IRepository<StudentRecordsConfiguration, Guid> configurations,
	IRepository<StudentRecordsPolicyVersion, Guid> versions) : DomainService
{
	public async Task<IReadOnlyList<StudentRecordsPolicySnapshot>> ListPublishedAsync(CancellationToken cancellationToken = default)
	{
		var tenantId = CurrentTenant.Id ?? throw new BusinessException(StudentRecordsErrorCodes.TenantRequired);
		var configurationQuery = await configurations.GetQueryableAsync();
		var versionQuery = await versions.GetQueryableAsync();
		var rows = await AsyncExecuter.ToListAsync(
			from configuration in configurationQuery
			where configuration.TenantId == tenantId && configuration.PublishedVersionId.HasValue
			join version in versionQuery.Where(x => x.TenantId == tenantId)
				on configuration.PublishedVersionId equals (Guid?)version.Id into versionRows
			from version in versionRows.DefaultIfEmpty()
			select new
			{
				configuration.AcademicYearId,
				configuration.PublishedVersionId,
				PolicyJson = version != null && version.ConfigurationId == configuration.Id ? version.PolicyJson : null,
				VersionNumber = version != null ? version.VersionNumber : 0
			}, cancellationToken);

		return rows.Select(row => row.PolicyJson == null
			? throw new BusinessException(StudentRecordsErrorCodes.InvalidPublishedVersion)
			: new StudentRecordsPolicySnapshot(StudentRecordsPolicy.FromJson(row.PolicyJson),
				row.PublishedVersionId, row.AcademicYearId, false, row.VersionNumber)).ToList();
	}


	public async Task<StudentRecordsPolicySnapshot> ResolveAsync(Guid? academicYearId)
	{
		if (!CurrentTenant.Id.HasValue) throw new BusinessException(StudentRecordsErrorCodes.TenantRequired);
		var query = await configurations.GetQueryableAsync();
		var configuration = await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.TenantId == CurrentTenant.Id &&
			x.PublishedVersionId.HasValue && (x.AcademicYearId == academicYearId || x.AcademicYearId == null))
			.OrderByDescending(x => x.AcademicYearId.HasValue));
		if (configuration == null) return new(StudentRecordsPolicy.Starter(), null, null, true);
		var version = await versions.GetAsync(configuration.PublishedVersionId!.Value);
		if (version.TenantId != CurrentTenant.Id || version.ConfigurationId != configuration.Id)
			throw new BusinessException(StudentRecordsErrorCodes.InvalidPublishedVersion);
		return new(StudentRecordsPolicy.FromJson(version.PolicyJson), version.Id, version.AcademicYearId, false, version.VersionNumber);
	}
}
