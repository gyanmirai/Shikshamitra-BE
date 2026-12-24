using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Calendar.Holidays;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.HR.Policies;

[RemoteService(false)]
public class PolicyHolidayImpactFinalizedHolidayReader(WorkCalendarHolidayResolver resolver)
	: ApplicationService, ITransientDependency
{
	public Task<List<WorkCalendarHoliday>> GetAsync(Guid academicYearId, WorkCalendarPolicy workCalendarPolicy)
		=> resolver.GetAsync(academicYearId, workCalendarPolicy);
}
