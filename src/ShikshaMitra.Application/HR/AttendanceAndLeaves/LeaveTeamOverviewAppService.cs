using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.HR.AttendanceAndLeaves.LeaveManagementInfo;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

/// <summary>Separate from leave management, whose request workflows are costly to build for a read.</summary>
[RemoteService(false)]
[Authorize]
public class LeaveTeamOverviewAppService(LeaveTeamOverviewReader reader) : ApplicationService, ILeaveTeamOverviewAppService
{
	public virtual Task<LeaveTeamOverviewDto> GetAsync() => reader.ReadAsync(windowDays: 14, upcomingLimit: 8);
}
