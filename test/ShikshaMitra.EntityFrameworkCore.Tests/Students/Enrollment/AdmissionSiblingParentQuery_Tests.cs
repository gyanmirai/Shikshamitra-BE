using System;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Data;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore.Tests.Students.Enrollment;

public class AdmissionSiblingParentQuery_Tests : ShikshaMitraEntityFrameworkCoreTestBase
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Protected_parent_contact_candidates_use_indexed_keys_and_scope(bool postgres)
	{
		var builder = new DbContextOptionsBuilder<ShikshaMitraDbContext>();
		if (postgres) builder.UseNpgsql("Host=127.0.0.1;Port=1;Database=translation_only;Username=translation_only;Timeout=1");
		else builder.UseSqlite("Data Source=:memory:");
		using var context = new ShikshaMitraDbContext(builder.Options) { LazyServiceProvider = GetRequiredService<IAbpLazyServiceProvider>() };
		var sourceApplicantId = Guid.NewGuid();
		var tenantId = Guid.NewGuid();
		var scoped = context.Set<AdmissionApplicant>().Where(applicant => applicant.Id == sourceApplicantId);
		var sql = EfCoreAdmissionApplicantRepository.BuildParentContactQuery(scoped, tenantId, ["test-lookup-key"]).ToQueryString();
		sql.ShouldContain("TenantId"); sql.ShouldContain("IsDeleted"); sql.ShouldContain("ExistingStudentId");
		sql.ShouldContain("ParentContactLookupKeys"); sql.ShouldContain("FamilyId"); sql.ShouldContain("DISTINCT");
		sql.ShouldNotContain("ExtraProperties"); sql.ShouldNotContain("json_extract"); sql.ShouldNotContain("jsonb_array_elements_text");
		if (postgres) sql.ShouldContain("&&");
		context.Database.GetDbConnection().State.ShouldBe(ConnectionState.Closed);
	}

	[Fact]
	public async Task Contact_lookup_updates_when_saved_parent_contacts_change()
	{
		using var tenant = GetRequiredService<ICurrentTenant>().Change(null);
		var repository = GetRequiredService<IAdmissionApplicantRepository>();
		var applicant = new AdmissionApplicant(Guid.NewGuid(), null, Guid.NewGuid(), "Lookup", null, "Student", null, null, null, Guid.NewGuid());
		applicant.SetProperty("AdmissionStudentField.Father.Mobile", "+91 98765 43210");
		await WithUnitOfWorkAsync(() => repository.InsertAsync(applicant, autoSave: true));
		await WithUnitOfWorkAsync(async () =>
		{
			var scoped = (await repository.GetQueryableAsync()).Where(x => x.Id == applicant.Id);
			(await repository.GetParentContactMatchingFamilyIdsAsync(scoped, [], ["9876543210"])).ShouldBe(new[] { applicant.FamilyId });
			var saved = await repository.GetAsync(applicant.Id);
			saved.SetProperty("AdmissionStudentField.Father.Mobile", "8765432109");
			await repository.UpdateAsync(saved, autoSave: true);
			(await repository.GetParentContactMatchingFamilyIdsAsync(scoped, [], ["9876543210"])).ShouldBeEmpty();
			(await repository.GetParentContactMatchingFamilyIdsAsync(scoped, [], ["8765432109"])).ShouldBe(new[] { applicant.FamilyId });
		});
	}
}
