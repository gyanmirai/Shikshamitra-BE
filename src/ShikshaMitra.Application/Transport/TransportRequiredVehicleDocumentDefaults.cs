using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Transport;

public class TransportRequiredVehicleDocumentDefaults(
	IRepository<TransportRequiredVehicleDocument, Guid> documents,
	IDataFilter<ISoftDelete> softDeleteFilter,
	ICurrentTenant tenant,
	IGuidGenerator ids
) : ITransientDependency
{
	public async Task EnsureAsync(Guid academicMediumId)
	{
		using (softDeleteFilter.Disable())
		{
			if (await documents.AnyAsync(x => x.AcademicMediumId == academicMediumId))
				return;
		}

		var names = new[] { "RC Certificate", "Insurance Certificate", "Fitness Certificate", "PUC Certificate", "Road Tax Receipt" };
		await documents.InsertManyAsync(names.Select(name =>
			new TransportRequiredVehicleDocument(ids.Create(), tenant.Id, academicMediumId, name, 10, "0,1,2,4")),
			autoSave: true);
	}
}
