using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.Academic.Timetable.Settings.LectureSlots;
using ShikshaMitra.Academic.Timetable.Settings.WeeklyLectureSlots;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.RoomsManagement.Rooms;
using ShikshaMitra.TenantSettings.Standards;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.Academic.Timetable.Timetables;

public partial class TimetableAppService
{
    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View)]
    public async Task<byte[]> GetClasswiseTimetablePdfAsync(Guid standardId, Guid divisionId)
    {
        await EnsureCurrentUserCanAccessAsync(standardId, divisionId, "timetable-export");
        var standard = await standardRepository.GetAsync(standardId);
        var division = await divisionRepository.GetAsync(divisionId);

        // Load tenant extra properties for header
        Tenant? tenant = null;
        if (CurrentTenant.Id.HasValue)
        {
            using (CurrentTenant.Change(null)) // switch to host to read tenant
            {
                tenant = await tenantRepository.FindAsync(CurrentTenant.Id.Value);
            }
        }

        var instituteName = tenant?.GetProperty<string>("InstituteName")
            ?? CurrentTenant.Name
            ?? "School";
        var addressParts = new[]
        {
            tenant?.GetProperty<string>("Address1"),
            tenant?.GetProperty<string>("Address2"),
            tenant?.GetProperty<string>("Address3"),
            tenant?.GetProperty<string>("City"),
            tenant?.GetProperty<string>("State")
        }.Where(p => !string.IsNullOrWhiteSpace(p));
        var address = string.Join(", ", addressParts);
        var contactNumber = tenant?.GetProperty<string>("ContactNumber");
        var identitySnapshot = await schoolIdentity.CaptureForStageAsync(standard.EducationMediumStageId);
        var identityAssets = await schoolIdentity.LoadAsync(identitySnapshot);
        var logoBytes = identityAssets.Logo;

        // Fetch timetable data
        var timetableDto = await GetByStandardAndDivisionAsync(standardId, divisionId);

        // Ordered days
        var dayOrder = new[] { "MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY", "FRIDAY", "SATURDAY" };
        var availableDays = dayOrder.Where(d => timetableDto.Days.ContainsKey(d)).ToList();

        // Collect all unique slot rows (by sequence, start, end across all days)
        var allSlots = availableDays
            .SelectMany(day => timetableDto.Days[day].Select(slot => (day, slot)))
            .GroupBy(x => (x.slot.Sequence, x.slot.StartTime, x.slot.EndTime))
            .OrderBy(g => g.Key.Sequence)
            .Select(g =>
            {
                var anySlot = g.First().slot;
                var cells = new Dictionary<string, TimetablePdfCell>();
                foreach (var (day, slot) in g)
                {
                    cells[day] = new TimetablePdfCell
                    {
                        SubjectNames = slot.Subjects.Select(s => s.Name).ToList(),
                        TeacherNames = slot.Subjects.Select(s => s.TeacherName ?? string.Empty).ToList()
                    };
                }
                return new TimetablePdfSlotRow
                {
                    Sequence = anySlot.Sequence,
                    StartTime = anySlot.StartTime,
                    EndTime = anySlot.EndTime,
                    IsBreak = anySlot.Type == SlotType.Break,
                    Cells = cells
                };
            }).ToList();

        var pdfModel = new TimetableReportPdfModel
        {
            InstituteName = instituteName,
            Address = string.IsNullOrWhiteSpace(address) ? null : address,
            ContactNumber = contactNumber,
            LogoBytes = logoBytes,
            BannerBytes = identityAssets.Banner,
            StandardName = standard.Name,
            DivisionName = division.Name,
            GeneratedAt = DateTime.Now,
            Days = availableDays,
            SlotRows = allSlots
        };

        return timetableReportPdfService.Generate(pdfModel);
    }

    [Authorize(ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View)]
    public async Task<SlotConfigResponseDto> GetSlotConfigByStandardAsync(Guid standardId)
    {
        await EnsureCurrentUserCanAccessStandardAsync(standardId, "timetable-slot-config-read");
        var config = await lectureSlotConfigRepository.FindByStandardIdAsync(standardId);
        if (config is null)
        {
            return new SlotConfigResponseDto { StandardId = standardId };
        }

        var dayNames = new[] { "MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY", "FRIDAY", "SATURDAY" };

        return new SlotConfigResponseDto
        {
            StandardId = standardId,
            Items = config.SlotGroups.Select(group => new SlotConfigItemDto
            {
                ApplicableDays = group.ActiveDays
                    .Where(i => i < dayNames.Length)
                    .Select(i => dayNames[i])
                    .ToList(),
                TimeSlots = group.TimeSlots.Select((ts, index) => new TimeSlotConfigDto
                {
                    Sequence = index + 1,
                    StartTime = ts.StartTime.ToString("HH:mm"),
                    EndTime = ts.EndTime.ToString("HH:mm"),
                    Type = ts.SlotType,
                    BreakType = ts.BreakType
                }).ToList()
            }).ToList()
        };
    }

    private async Task EnsureCurrentUserCanAccessAsync(
        Guid standardId,
        Guid divisionId,
        string operation)
    {
        await userScopeAccessService.EnsureCurrentUserCanAccessAsync(
            new Timetable(Guid.Empty, CurrentTenant.Id, standardId, divisionId),
            operation: operation);
    }

    private async Task EnsureCurrentUserCanAccessStandardAsync(Guid standardId, string operation)
    {
        var scope = await userScopeAccessService.GetCurrentUserScopeAsync();
        if (scope.IsAdmin || scope.HasTenantWideScope())
        {
            return;
        }

        var divisions = await divisionRepository.GetListAsync(division => division.StandardId == standardId);
        var hasAccess = divisions.Any(division => UserScopeQueryExtensions.HasAccessToEntity(
            new Timetable(Guid.Empty, CurrentTenant.Id, standardId, division.Id), scope));

        if (!hasAccess)
        {
            throw new BusinessException(UserScopeErrorCodes.AccessDenied)
                .WithData("Operation", operation)
                .WithData("StandardId", standardId);
        }
    }
}
