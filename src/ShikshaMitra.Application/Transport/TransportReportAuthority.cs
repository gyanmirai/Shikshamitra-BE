using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Records;
using ShikshaMitra.TenantSettings.AcademicYears;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using T = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Transport;
using H = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
public class TransportReportAuthority(
	TransportAcademicScope scope, TransportAttendanceRosterAccess rosterAccess,
	TransportStaffEnrollmentAccess staffAccess,
	StudentRecordsActorService actor, StudentRecordsAccessService recordsAccess,
	IUserScopeAccessService scopes, IPermissionChecker permissions) : ApplicationService, ITransientDependency
{
	internal async Task<(AcademicYear Year, bool FullMedium)> EnsureContextAsync(Guid yearId, Guid mediumId)
	{
		await actor.EnsureActiveAsync();
		if (!await permissions.IsGrantedAsync(T.Reports.View)) throw new AbpAuthorizationException();
		yearId = await scope.ResolveYearIdAsync(yearId, mediumId);
		var year = await scope.EnsureAsync(yearId, nameof(EnsureContextAsync));
		var full = await rosterAccess.CanAccessAsync(CurrentTenant.Id!.Value, CurrentUser.Id!.Value, yearId);
		return (year, full);
	}

	internal async Task<List<TransportReportDefinition>> AllowedAsync(bool fullMedium, Guid yearId)
	{
		var result = new List<TransportReportDefinition>();
		var grants = new Dictionary<string, bool>();
		bool? officeAttendance = null;
		foreach (var definition in TransportReportCriteria.Definitions)
		{
			if (definition.FullMedium && !fullMedium) continue;
			var canRead = true;
			foreach (var permission in definition.Permissions)
			{
				if (!grants.TryGetValue(permission, out var allowed))
					grants[permission] = allowed = await permissions.IsGrantedAsync(permission);
				if (allowed) continue;
				canRead = false;
				break;
			}
			if (canRead && definition.Display.Id == "StaffDocuments")
				canRead = await permissions.IsGrantedAsync(H.Employee_EmployeeList.View);
			if (canRead && definition.Permissions.Contains(T.Attendance.View))
			{
				officeAttendance ??= await CanReadOfficeAttendanceAsync(yearId);
				canRead = officeAttendance.Value;
			}
			if (canRead) result.Add(definition);
		}
		return result;
	}

	public Task<bool> CanGenerateAsync() => permissions.IsGrantedAsync(T.Reports.Add);

	internal async Task<(AcademicYear Year, bool FullMedium)> EnsureReadAsync(TransportReportRequestDto input)
	{
		var context = await EnsureContextAsync(input.AcademicYearId, input.AcademicMediumId);
		var definition = TransportReportCriteria.Resolve(input.ReportType);
		if (definition.FullMedium && !context.FullMedium) throw new AbpAuthorizationException();
		foreach (var permission in definition.Permissions)
			if (!await permissions.IsGrantedAsync(permission)) throw new AbpAuthorizationException();
		if (definition.Permissions.Contains(T.Attendance.View) && !await CanReadOfficeAttendanceAsync(context.Year.Id))
			throw new AbpAuthorizationException();
		if (input.ReportType == "StaffDocuments" && !await permissions.IsGrantedAsync(H.Employee_EmployeeList.View))
			throw new AbpAuthorizationException();
		return context;
	}

	private async Task<bool> CanReadOfficeAttendanceAsync(Guid yearId) =>
		(await rosterAccess.ResolveAsync(CurrentTenant.Id!.Value, CurrentUser.Id!.Value, yearId)).IsOffice;

	internal async Task<string> CaptureAsync(TransportReportRequestDto input)
	{
		await EnsureReadAsync(input);
		var node = JsonSerializer.SerializeToNode(await scopes.GetCurrentUserScopeAsync())!.AsObject();
		node.Remove("CalculatedAt");
		node.Remove("FromCache");
		foreach (var property in node.ToArray())
			if (property.Value is JsonArray array)
				node[property.Key] = new JsonArray(array.OrderBy(value => value?.ToJsonString(), StringComparer.Ordinal)
					.Select(value => value?.DeepClone()).ToArray());
		var roles = (await recordsAccess.GetDatabaseRoleNamesAsync()).OrderBy(role => role, StringComparer.Ordinal);
		return StudentRecordPayloadService.Hash(JsonSerializer.Serialize(new { scope = node, roles }));
	}

	internal async Task EnsureEmployeesAsync(Guid[] employeeIds)
	{
		var ids = employeeIds.Distinct().ToArray();
		if (ids.Length == 0) return;
		if (!await permissions.IsGrantedAsync(H.Employee_EmployeeList.View)) throw new AbpAuthorizationException();
		var query = await staffAccess.GetScopedEmployeesAsync();
		if (await AsyncExecuter.CountAsync(query.Where(row => Enumerable.Contains(ids, row.Id))) != ids.Length)
			throw new AbpAuthorizationException();
	}
}

internal sealed record TransportReportSubjects(Guid[] StudentIds, Guid[] EmployeeIds, Guid[] FinanceAccountIds);
