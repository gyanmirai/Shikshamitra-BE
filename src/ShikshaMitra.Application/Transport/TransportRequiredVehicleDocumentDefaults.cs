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

namespace ShikshaMitra.Transport;

public class TransportRequiredVehicleDocumentDefaults(
	IRepository<TransportRequiredVehicleDocument, Guid> documents,
	IDataFilter<ISoftDelete> softDeleteFilter,
	ICurrentTenant tenant,
	IGuidGenerator ids,
	ITransportSettingsDependencyLock dependencyLock,
	IUnitOfWorkManager units
) : ITransientDependency
{
	public async Task EnsureAsync(Guid academicYearId)
	{
		using (softDeleteFilter.Disable())
		{
			if (await documents.AnyAsync(x => x.AcademicYearId == academicYearId))
				return;
		}

		using var unit = units.Begin(requiresNew: units.Current?.Options.IsTransactional != true, isTransactional: true);
		await dependencyLock.AcquireAsync();
		using (softDeleteFilter.Disable())
		{
			if (await documents.AnyAsync(x => x.AcademicYearId == academicYearId))
			{
				await unit.CompleteAsync();
				return;
			}
		}

		var names = new[] { "RC Certificate", "Insurance Certificate", "Fitness Certificate", "PUC Certificate", "Road Tax Receipt" };
		await documents.InsertManyAsync(names.Select(name =>
		{
			var document = new TransportRequiredVehicleDocument(ids.Create(), tenant.Id, Guid.Empty, name, 10, "0,1,2,4");
			document.SetAcademicYear(academicYearId);
			return document;
		}),
			autoSave: true);
		await unit.CompleteAsync();
	}
}
