using System;
using System.Threading.Tasks;
using ShikshaMitra.TenantSettings.AcademicSetups.Formatting;
using ShikshaMitra.TenantSettings.Formatting;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.TenantSettings.RoomsManagement.Rooms;

public class RoomFeatureDataSeedContributor(
	IRepository<RoomFeature, Guid> repository, ICurrentTenant currentTenant, IGuidGenerator guidGenerator,
	InstituteFieldFormattingStore formatting, IDataFilter<ISoftDelete> softDeleteFilter)
	: IDataSeedContributor, ITransientDependency
{
	[UnitOfWork]
	public virtual async Task SeedAsync(DataSeedContext context)
	{
		using (currentTenant.Change(context.TenantId))
		{
			// Existing catalogues include the initial defaults. Later edits and deletions are intentional.
			using (softDeleteFilter.Disable())
			{
				if (await repository.AnyAsync(x => x.TenantId == context.TenantId)) return;
			}

			var mode = (await formatting.GetAsync("rooms"))["featureName"];
			foreach (var name in RoomFeatureDefaults.Names)
			{
				var formatted = AcademicNameFormatter.Format(name, mode);
				await repository.InsertAsync(new RoomFeature(guidGenerator.Create(), context.TenantId, formatted));
			}
		}
	}
}
