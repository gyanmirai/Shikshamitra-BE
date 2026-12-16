using System.Net;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Academic.Timetable;

[Collection(ApiTestCollection.Name)]
public class DailyTimetableAuthorizationApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
    [Theory]
    [InlineData("__none__")]
    [InlineData(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.Add)]
    public async Task Daily_grid_requires_timetable_view(string permission)
    {
        using var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, TestAuthHandler.TestTenantId);
        client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, permission);
        using var response = await client.GetAsync("/api/academics/timetable/management/daily-grid");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
