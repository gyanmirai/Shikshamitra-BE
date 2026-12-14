using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.Settings.LectureSlots;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using ShikshaMitra.TenantSettings.RoomsManagement;
using ShikshaMitra.TenantSettings.RoomsManagement.Buildings;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.RoomsManagement.RoomTypes;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.TenantSettings;

[Trait("Module", "TenantSettings"), Trait("Tier", "Critical")]
public class RoomTemplateHistoryApi_Tests(AcademicSetupValidationFactory factory)
    : IClassFixture<AcademicSetupValidationFactory>
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Room_delete_reports_retained_teaching_template_dependencies(bool archiveTemplate, bool archiveSlotGroup)
    {
        const string shiftRoute = "/api/app/shift-management";
        const string classRoute = "/api/app/standard";
        const string roomRoute = "/api/app/room";
        const string lectureSlotRoute = "/api/academics/timetable/settings/lecture-slots";
        var scenario = archiveTemplate ? "archive template" : archiveSlotGroup ? "archive group" : "active";
        using var client = factory.CreateClient();
        var stageId = await factory.SeedStageAsync();
        var input = await SeedRoomInputAsync(scenario);
        using var createRoom = await client.PostAsJsonAsync("/api/institute-setup/rooms", input);
        createRoom.StatusCode.ShouldBe(HttpStatusCode.Created, await createRoom.Content.ReadAsStringAsync());
        var room = (await createRoom.Content.ReadFromJsonAsync<RoomDto>())!;

        using var createShift = await client.PostAsJsonAsync(shiftRoute, new
        {
            shiftName = $"Room shift {scenario}", startTime = "08:00:00", endTime = "12:00:00"
        });
        createShift.EnsureSuccessStatusCode();
        var shift = (await createShift.Content.ReadFromJsonAsync<ShiftManagementDto>())!;
        using var createClass = await client.PostAsJsonAsync(classRoute, new
        {
            name = "Template classroom", ageLowerLimit = 6, educationMediumStageId = stageId, shiftId = shift.Id
        });
        createClass.EnsureSuccessStatusCode();
        var standard = (await createClass.Content.ReadFromJsonAsync<StandardDto>())!;

        using var createTemplate = await client.PostAsJsonAsync(lectureSlotRoute, new CreateLectureSlotDto
        {
            StandardId = standard.Id,
            SchoolHours = "08:00-12:00",
            SlotConfigurations =
            [
                new()
                {
                    TotalSlots = 1,
                    WeekRange = [(int)TimetableDayOfWeek.Monday, (int)TimetableDayOfWeek.Friday],
                    TimeSlots = [new() { StartTime = new(8, 0), EndTime = new(8, 45), SlotType = SlotType.Period, RoomId = room.Id }]
                }
            ]
        });
        createTemplate.StatusCode.ShouldBe(HttpStatusCode.OK, await createTemplate.Content.ReadAsStringAsync());
        var template = (await createTemplate.Content.ReadFromJsonAsync<LectureSlotDto>())!;
        template.SlotConfigurations.Single().TimeSlots.Single().RoomId.ShouldBe(room.Id);

        if (archiveTemplate || archiveSlotGroup)
            await ArchiveTemplateReferenceAsync(template.Id, archiveTemplate, archiveSlotGroup);

        using var viewer = factory.CreateClient();
        viewer.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader,
            ShikshaMitraSubmodulePermissions.InstituteSetup.RoomManagement.View);
        using var denied = await viewer.DeleteAsync($"{roomRoute}/{room.Id}");
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var deletion = await client.DeleteAsync($"{roomRoute}/{room.Id}");
        var error = await deletion.Content.ReadAsStringAsync();
        deletion.StatusCode.ShouldBe(HttpStatusCode.BadRequest, error);
        error.ShouldContain(RoomsManagementErrorCodes.RoomInUse);
        (await client.GetFromJsonAsync<RoomDto>($"{roomRoute}/{room.Id}"))!.RoomName.ShouldBe(room.RoomName);
        await AssertRetainedTemplateAsync(template.Id, room.Id, archiveTemplate, archiveSlotGroup);

        input.RoomName = $"Unused room {scenario}";
        using var createUnused = await client.PostAsJsonAsync("/api/institute-setup/rooms", input);
        createUnused.StatusCode.ShouldBe(HttpStatusCode.Created, await createUnused.Content.ReadAsStringAsync());
        var unused = (await createUnused.Content.ReadFromJsonAsync<RoomDto>())!;
        using var deleteUnused = await client.DeleteAsync($"{roomRoute}/{unused.Id}");
        deleteUnused.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleteUnused.Content.ReadAsStringAsync());
    }

    private async Task ArchiveTemplateReferenceAsync(Guid templateId, bool archiveTemplate, bool archiveSlotGroup)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
        using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var template = await services.GetRequiredService<ILectureSlotConfigRepository>().GetAsync(templateId);
        if (archiveTemplate)
            template.IsDeleted = true;
        if (archiveSlotGroup)
            template.SlotGroups.Single().IsDeleted = true;
        await unit.CompleteAsync();
    }

    private async Task AssertRetainedTemplateAsync(Guid templateId, Guid roomId, bool archiveTemplate, bool archiveSlotGroup)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
        using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        using var includeArchived = services.GetRequiredService<IDataFilter>().Disable<ISoftDelete>();
        var template = await services.GetRequiredService<ILectureSlotConfigRepository>().GetAsync(templateId);
        template.IsDeleted.ShouldBe(archiveTemplate);
        var group = template.SlotGroups.Single();
        group.IsDeleted.ShouldBe(archiveSlotGroup);
        group.TenantId.ShouldBe(template.TenantId);
        group.TimeSlots.Single().RoomId.ShouldBe(roomId);
        await unit.CompleteAsync();
    }

    private async Task<CreateUpdateRoomDto> SeedRoomInputAsync(string scenario)
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
        using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
        var building = await services.GetRequiredService<IRepository<Building, Guid>>().InsertAsync(
            new Building { BuildingName = $"Teaching block {scenario}", TotalFloors = 1 }, autoSave: true);
        var floor = await services.GetRequiredService<IRepository<Floor, Guid>>().InsertAsync(
            new Floor { BuildingId = building.Id, FloorName = "Ground", FloorNo = 0, TotalRoom = 4 }, autoSave: true);
        var types = services.GetRequiredService<IRepository<RoomType, Guid>>();
        var type = await types.FindAsync(x => x.ShortName == "CR")
            ?? await types.InsertAsync(new RoomType { RoomTypeName = "Classroom", ShortName = "CR" }, autoSave: true);
        await unit.CompleteAsync();
        return new()
        {
            RoomName = $"Template room {scenario}", BuildingId = building.Id, FloorId = floor.Id, RoomTypeId = type.Id,
            Capacity = 4, BenchCapacity = 2, ColumnRows = [2]
        };
    }
}
