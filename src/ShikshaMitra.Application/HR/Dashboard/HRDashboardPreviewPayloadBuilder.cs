using System;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Dashboard;

[RemoteService(false)]
public class HRDashboardPreviewPayloadBuilder(
	HRDashboardAttendancePreviewReader attendanceReader,
	HRDashboardPayrollReader payrollReader) : ApplicationService
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	public async Task<string> BuildAsync(string dashboardKey, UserScopeContext scope)
	{
		var date = HRDashboardOperationalReader.SchoolDate(new DateTimeOffset(Clock.Now.ToUniversalTime()));
		return dashboardKey switch
		{
			HrDashboardKeys.Attendance => JsonSerializer.Serialize(await attendanceReader.BuildAsync(date, scope), JsonOptions),
			HrDashboardKeys.Payroll => JsonSerializer.Serialize(await payrollReader.BuildAsync(date, scope), JsonOptions),
			_ => throw new BusinessException(HRErrorCodes.DashboardInvalidKey)
		};
	}
}
