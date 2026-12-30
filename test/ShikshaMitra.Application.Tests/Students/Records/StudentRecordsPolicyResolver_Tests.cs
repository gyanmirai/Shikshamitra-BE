using System;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.Students.Records;

public class StudentRecordsPolicyResolver_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	[Fact]
	public async Task Existing_published_year_and_school_policies_remain_effective_and_drafts_do_not_override_them()
	{
		var tenantId = Guid.NewGuid(); var yearId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var resolver = GetRequiredService<StudentRecordsPolicyResolver>();
		(await WithUnitOfWorkAsync(() => resolver.ResolveAsync(yearId))).IsStarter.ShouldBeTrue();
		var school = StudentRecordsPolicy.Starter(); school.Provisioning.Mode = "Full";
		var year = StudentRecordsPolicy.Starter(); year.Provisioning.Mode = "OnboardingOnly";

		await WithUnitOfWorkAsync(async () =>
		{
			var configs = GetRequiredService<IRepository<StudentRecordsConfiguration, Guid>>();
			var versions = GetRequiredService<IRepository<StudentRecordsPolicyVersion, Guid>>();
			var schoolConfig = await configs.InsertAsync(new StudentRecordsConfiguration(Guid.NewGuid(), tenantId, null, school.ToJson()), true);
			var schoolVersion = await versions.InsertAsync(new StudentRecordsPolicyVersion(Guid.NewGuid(), tenantId, schoolConfig.Id, null, 1, school.ToJson()), true);
			schoolConfig.Publish(schoolVersion.Id);
			await configs.UpdateAsync(schoolConfig, true);
			await configs.InsertAsync(new StudentRecordsConfiguration(Guid.NewGuid(), tenantId, yearId, year.ToJson()), true);
		});

		(await WithUnitOfWorkAsync(() => resolver.ResolveAsync(yearId))).Policy.Provisioning.Mode.ShouldBe("Full");
		await WithUnitOfWorkAsync(async () =>
		{
			var configs = GetRequiredService<IRepository<StudentRecordsConfiguration, Guid>>();
			var yearConfig = await configs.GetAsync(row => row.TenantId == tenantId && row.AcademicYearId == yearId);
			var version = await GetRequiredService<IRepository<StudentRecordsPolicyVersion, Guid>>().InsertAsync(
				new StudentRecordsPolicyVersion(Guid.NewGuid(), tenantId, yearConfig.Id, yearId, 1, year.ToJson()), true);
			yearConfig.Publish(version.Id);
			await configs.UpdateAsync(yearConfig, true);
		});
		(await WithUnitOfWorkAsync(() => resolver.ResolveAsync(yearId))).Policy.Provisioning.Mode.ShouldBe("OnboardingOnly");
		(await WithUnitOfWorkAsync(() => resolver.ResolveAsync(null))).Policy.Provisioning.Mode.ShouldBe("Full");
		using var foreign = GetRequiredService<ICurrentTenant>().Change(Guid.NewGuid());
		(await WithUnitOfWorkAsync(() => resolver.ResolveAsync(yearId))).IsStarter.ShouldBeTrue();
	}
}
