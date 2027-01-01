using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Records;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using P = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

[RemoteService(false)]
public class AdmissionReportAuthority(IPermissionChecker permissions, IUserScopeAccessService scopes,
	StudentRecordsActorService actors, StudentRecordsAccessService recordsAccess) : ApplicationService, ITransientDependency
{
	private sealed record Access(bool Inquiry, bool Applications, bool AdmissionDocuments, bool Setup);

	public async Task EnsureActorAsync()
	{
		await actors.EnsureActiveAsync();
		if (!await permissions.IsGrantedAsync(P.AdmissionReports.View)) throw new AbpAuthorizationException();
	}

	public async Task<(List<string> Types, List<string> DocumentSections)> OptionsAsync()
	{
		await EnsureActorAsync();
		var access = await GetAccessAsync();
		var sections = new List<string>();
		if (access.AdmissionDocuments) sections.Add("admissions");
		if (access.Setup) sections.Add("setup");

		return (AdmissionReportCriteria.Types.Where(type => CanRead(type, null, access)).ToList(), sections);
	}

	public async Task<bool> CanGenerateAsync() => await permissions.IsGrantedAsync(P.AdmissionReports.Add);

	public async Task EnsureReadAsync(AdmissionReportInput input)
	{
		await EnsureActorAsync();
		var access = await GetAccessAsync();
		if (input.ReportType == "Documents" && input.DocumentSection == null)
			input.DocumentSection = access.AdmissionDocuments ? "admissions" : "setup";
		if (!CanRead(input.ReportType, input.DocumentSection, access)) throw new AbpAuthorizationException();
		var scope = await scopes.GetCurrentUserScopeAsync();
		if (scope.TenantId != CurrentTenant.Id || !scope.HasAnyAccess ||
			(!scope.HasAcademicYearWideScope(input.AcademicYearId) && !scope.AcademicYearIds.Contains(input.AcademicYearId)))
			throw new AbpAuthorizationException();
	}

	public async Task<string> CaptureAsync(AdmissionReportInput input)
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

	private async Task<Access> GetAccessAsync()
	{
		var grants = await permissions.IsGrantedAsync([P.AdmissionInquiries.View, P.AdmissionApplications.View,
			P.AdmissionDocuments.View, P.StudentOnboarding.View]);
		return new(grants.Result[P.AdmissionInquiries.View] == PermissionGrantResult.Granted,
			grants.Result[P.AdmissionApplications.View] == PermissionGrantResult.Granted,
			grants.Result[P.AdmissionDocuments.View] == PermissionGrantResult.Granted,
			grants.Result[P.StudentOnboarding.View] == PermissionGrantResult.Granted);
	}

	private static bool CanRead(string type, string? section, Access access) => type switch
	{
		"Inquiry" => access.Inquiry,
		"Applications" => access.Applications,
		"Decisions" => access.Applications && access.Setup,
		"Documents" => section switch
		{
			"admissions" => access.AdmissionDocuments,
			"setup" => access.Setup,
			_ => access.AdmissionDocuments || access.Setup
		},
		"Overview" => access.Inquiry && access.Applications && access.Setup,
		_ => false
	};
}
