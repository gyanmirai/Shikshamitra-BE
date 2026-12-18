using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Microsoft.AspNetCore.Authorization;
using H = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR;

namespace ShikshaMitra.Transport;

[RemoteService(false)]
public class TransportReportOptionsReader(
	TransportReportAuthority authority, TransportStaffDocumentPolicy staffDocuments,
	TransportStaffEnrollmentAccess staffAccess, StudentScopeAccessService studentScope,
	IRepository<TransportRoute, Guid> routes, IRepository<TransportStop, Guid> stops,
	IRepository<TransportVehicle, Guid> vehicles, IRepository<TransportStaff, Guid> staff,
	IRepository<TransportZoneArea, Guid> zones,
	IRepository<TransportRequiredVehicleDocument, Guid> vehicleDocuments,
	IRepository<Standard, Guid> standards, IRepository<EducationMediumStage, Guid> stages,
	IRepository<Division, Guid> divisions, IRepository<EducationMedium, Guid> media,
	IRepository<EducationBoard, Guid> boards) : ApplicationService, ITransientDependency
{
	public async Task<TransportReportOptionsDto> GetAsync(Guid yearId, Guid mediumId)
	{
		var context = await authority.EnsureContextAsync(yearId, mediumId);
		yearId = context.Year.Id;
		var definitions = await authority.AllowedAsync(context.FullMedium, yearId);
		var filters = definitions.SelectMany(definition => definition.Display.Filters).ToHashSet();
		var result = new TransportReportOptionsDto
		{
			AcademicYearName = context.Year.Name,
			CanGenerate = await authority.CanGenerateAsync(),
			Options = await ReadLookupsAsync(yearId, filters, context.FullMedium)
		};
		foreach (var definition in definitions)
		{
			var display = definition.Display;
			if (display.Filters.Contains("documentType"))
				display = display with { DocumentTypes = await GetDocumentTypesAsync(display.Id, yearId) };
			result.ReportTypes.Add(display);
		}
		return result;
	}

	internal async Task ValidateLookupsAsync(TransportReportRequestDto input, bool fullMedium)
	{
		var filters = new Dictionary<string, string?>
		{
			["routeId"] = input.RouteId?.ToString(), ["stopId"] = input.StopId?.ToString(),
			["vehicleId"] = input.VehicleId?.ToString(), ["staffId"] = input.StaffId?.ToString(),
			["standardId"] = input.StandardId?.ToString(), ["divisionId"] = input.DivisionId?.ToString(),
			["zoneId"] = input.ZoneId
		};
		var selected = filters.Where(pair => pair.Value != null).ToDictionary(pair => pair.Key, pair => pair.Value!);
		if (selected.Count > 0)
		{
			var options = await ReadLookupsAsync(input.AcademicYearId, selected.Keys.ToHashSet(), fullMedium);
			foreach (var (key, value) in selected)
				if (!options.TryGetValue(key, out var choices) || !choices.Any(choice => choice.Id == value))
					throw TransportReportCriteria.Invalid(key);
			if (input.StandardId.HasValue && input.DivisionId.HasValue &&
				options["divisionId"].First(option => option.Id == input.DivisionId.ToString()).StandardId != input.StandardId.ToString())
				throw TransportReportCriteria.Invalid("divisionId");
		}
		if (input.DocumentType != null && !(await GetDocumentTypesAsync(input.ReportType, input.AcademicYearId))
			.Any(option => string.Equals(option.Id, input.DocumentType, StringComparison.OrdinalIgnoreCase)))
			throw TransportReportCriteria.Invalid("documentType");
	}

	private async Task<Dictionary<string, List<TransportReportOption>>> ReadLookupsAsync(Guid yearId,
		HashSet<string> fields, bool fullMedium)
	{
		var tenant = CurrentTenant.Id;
		var result = new Dictionary<string, List<TransportReportOption>>();
		if (fields.Contains("routeId")) result["routeId"] = (await routes.GetListAsync(row => row.TenantId == tenant && row.AcademicYearId == yearId))
			.Select(row => new TransportReportOption(row.Id.ToString(), $"{row.RouteName} · {row.RouteCode}")).OrderBy(row => row.Name).ToList();
		if (fields.Contains("stopId")) result["stopId"] = (await stops.GetListAsync(row => row.TenantId == tenant && row.AcademicYearId == yearId))
			.Select(row => new TransportReportOption(row.Id.ToString(), row.StopName)).OrderBy(row => row.Name).ToList();
		if (fields.Contains("vehicleId")) result["vehicleId"] = (await vehicles.GetListAsync(row => row.TenantId == tenant && row.AcademicYearId == yearId))
			.Select(row => new TransportReportOption(row.Id.ToString(), row.RegistrationNo)).OrderBy(row => row.Name).ToList();
		if (fields.Contains("staffId"))
		{
			var profiles = await staff.GetListAsync(row => row.TenantId == tenant && row.AcademicYearId == yearId);
			var employeeIds = profiles.Select(profile => profile.EmployeeId).Distinct().ToArray();
			var names = new List<TransportReportOption>();
			if (employeeIds.Length > 0 && await AuthorizationService.IsGrantedAsync(H.Employee_EmployeeList.View))
			{
				var query = await staffAccess.GetScopedEmployeesAsync();
				var people = (await AsyncExecuter.ToListAsync(query.Where(row => Enumerable.Contains(employeeIds, row.Id)))).ToDictionary(row => row.Id);
				foreach (var profile in profiles)
					if (people.TryGetValue(profile.EmployeeId, out var person)) names.Add(new(profile.Id.ToString(), $"{person.EmployeeNameWithFather} · {profile.Role}"));
			}
			result["staffId"] = names.OrderBy(row => row.Name).ToList();
		}
		if (fields.Contains("zoneId")) result["zoneId"] = (await zones.GetListAsync(row => row.TenantId == tenant && row.AcademicYearId == yearId))
			.Select(row => new TransportReportOption(row.Id.ToString(), row.Name)).OrderBy(row => row.Name).ToList();
		if (fields.Contains("standardId") || fields.Contains("divisionId"))
		{
			var classQuery = from standard in await standards.GetQueryableAsync()
				join stage in await stages.GetQueryableAsync() on standard.EducationMediumStageId equals stage.Id
				join medium in await media.GetQueryableAsync() on stage.EducationMediumId equals medium.Id
				join board in await boards.GetQueryableAsync() on medium.EducationBoardId equals board.Id
				where standard.TenantId == tenant && stage.TenantId == tenant && medium.TenantId == tenant &&
					board.TenantId == tenant && board.AcademicYearId == yearId
				select new { standard.Id, standard.SortOrder, standard.Name, Board = board.Name, Medium = medium.Name };
			var classes = await AsyncExecuter.ToListAsync(classQuery);
			var classIds = classes.Select(row => row.Id).ToArray();
			var divisionQuery = (await divisions.GetQueryableAsync()).Where(row => row.TenantId == tenant && Enumerable.Contains(classIds, row.StandardId));
			var accessibleDivisions = await AsyncExecuter.ToListAsync(await studentScope.ApplyCurrentUserDivisionScopeAsync(divisionQuery, yearId));
			var allowedClassIds = accessibleDivisions.Select(row => row.StandardId).ToHashSet();
			if (fields.Contains("standardId")) result["standardId"] = classes.Where(row => fullMedium || allowedClassIds.Contains(row.Id))
				.OrderBy(row => row.SortOrder).ThenBy(row => row.Name).Select(row => new TransportReportOption(row.Id.ToString(), $"{row.Name} · {row.Board} / {row.Medium}")).ToList();
			if (fields.Contains("divisionId")) result["divisionId"] = accessibleDivisions.OrderBy(row => row.SortOrder).ThenBy(row => row.Name)
				.Select(row => new TransportReportOption(row.Id.ToString(), row.Name, row.StandardId.ToString())).ToList();
		}
		return result;
	}

	internal async Task<TransportReportOption[]> GetDocumentTypesAsync(string reportType, Guid yearId)
	{
		if (reportType == "VehicleDocuments")
		{
			var configured = await vehicleDocuments.GetListAsync(row => row.AcademicYearId == yearId && row.TenantId == CurrentTenant.Id && row.IsActive);
			var common = new[] { "Insurance Certificate", "PUC Certificate", "Fitness Certificate", "Road Tax Receipt" };
			return configured.Select(row => row.Name).Concat(common).Distinct(StringComparer.OrdinalIgnoreCase)
				.OrderBy(name => name).Select(name => new TransportReportOption(name, name)).ToArray();
		}
		if (reportType == "StaffDocuments")
		{
			var configured = await staffDocuments.GetDefinitionsAsync();
			return configured.Driver.Concat(configured.Conductor).Select(row => row.DocumentName).Append("Driving licence")
				.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).Select(name => new TransportReportOption(name, name)).ToArray();
		}
		return [];
	}
}
