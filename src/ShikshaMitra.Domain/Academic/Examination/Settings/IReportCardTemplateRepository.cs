using System;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Examination.Settings;

public interface IReportCardTemplateRepository : IRepository<ReportCardTemplate, Guid>
{
	Task LockForActivationAsync(Guid tenantId, Guid standardId);
}
