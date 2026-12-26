using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.StudentDiary;

public class StudentDiaryCategoryDataSeedContributor(
	IRepository<StudentDiaryRemarkCategory, Guid> categories, ICurrentTenant currentTenant,
	IDataFilter<ISoftDelete> softDeleteFilter, IGuidGenerator guids) : IDataSeedContributor, ITransientDependency
{
	[UnitOfWork]
	public virtual async Task SeedAsync(DataSeedContext context)
	{
		var tenantId = context.TenantId ?? currentTenant.Id;
		if (!tenantId.HasValue) return;
		using (currentTenant.Change(tenantId))
		{
			// Any catalogue history means the school has already initialized its categories.
			// Respect renamed, archived and deleted entries, even if the active list is empty.
			using (softDeleteFilter.Disable())
				if (await categories.AnyAsync(item => item.TenantId == tenantId)) return;

			var names = new[] { "ID card", "Uniform", "Classroom conduct", "School rules", "Other" };
			await categories.InsertManyAsync(names.Select((name, order) =>
				new StudentDiaryRemarkCategory(guids.Create(), tenantId, name, order)), autoSave: true);
		}
	}
}
