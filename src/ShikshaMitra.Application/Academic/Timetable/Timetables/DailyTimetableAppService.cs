using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Setup;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Academic.Timetable.Timetables;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View)]
public class DailyTimetableAppService(AcademicSetupAccess identity, DailyTimetableReader timetable)
    : ApplicationService, IDailyTimetableAppService
{
    public async Task<PagedResultDto<DailyTimetableRowDto>> GetAsync(DailyTimetableInput input) =>
        await timetable.ReadAsync(input, await identity.RequireIdentityAsync());
}
