using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using Shouldly;
using Xunit;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.Dashboard;

public partial class StudentModuleDashboardApi_Tests
{
	[Fact]
	public async Task Old_dashboard_preview_parameters_cannot_switch_an_admins_role()
	{
		var adminId = await SeedAdminAsync();
		using var admin = AdminClient(adminId, P.Attendance_MarkAttendance.View, ShikshaMitraSubModulePermissions.Attendance);
		var context = await admin.GetFromJsonAsync<JsonElement>($"{Root}/context");
		context.GetProperty("mode").GetString().ShouldBe("admin");
		context.TryGetProperty("previewModes", out _).ShouldBeFalse();

		var year = $"academicYearId={Factory.SeededAcademicYearId}";
		var attendance = await admin.GetFromJsonAsync<StudentModuleDashboardSectionDto>(
			$"{Root}/sections/attendance?{year}&preview=principal", JsonOptions);
		attendance!.AttendanceToday!.Href.ShouldNotContain("status=all");
		attendance.AttendanceToday.Href.ShouldNotContain("preview=");
		using var registers = await admin.GetAsync($"{Root}/attendance-registers?{year}&status=all&preview=principal");
		registers.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}
}
