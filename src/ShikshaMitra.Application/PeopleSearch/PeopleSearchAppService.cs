using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees.Search;
using ShikshaMitra.Students.Records;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Auditing;
using Volo.Abp.Authorization;
using Volo.Abp.Identity;
using Volo.Abp.Uow;
using Volo.Abp.Validation;

namespace ShikshaMitra.PeopleSearch;

[Authorize, DisableAuditing, RemoteService(false)]
public class PeopleSearchAppService(StudentPeopleSearchReader students, StaffPeopleSearchReader staff, IIdentityUserRepository identities)
	: ApplicationService, IPeopleSearchAppService
{
	[UnitOfWork(false)]
	public virtual async Task<PeopleSearchResponse> SearchAsync(PeopleSearchInput input, CancellationToken cancellationToken = default)
	{
		if (CurrentUser.Id is not Guid actorId || CurrentTenant.Id is not Guid tenantId || tenantId == Guid.Empty || CurrentUser.TenantId != tenantId)
			throw new AbpAuthorizationException("People search requires a signed-in school account.");

		var term = string.Join(' ', input.Query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
		if (term.Length is < 2 or > 80 || input.Scope is not ("all" or "students" or "staff"))
			throw new AbpValidationException("Enter between 2 and 80 characters and select a valid people search scope.");

		var canReadStudents = input.Scope != "staff" && await AuthorizationService.IsGrantedAsync(
			ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View);
		var canReadStaff = input.Scope != "students" && await AuthorizationService.IsGrantedAsync(
			ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View);
		if (!canReadStudents && !canReadStaff)
			throw new AbpAuthorizationException("The requested people directory is unavailable to this account.");

		if (canReadStaff && !canReadStudents)
		{
			var actor = await identities.FindAsync(actorId, cancellationToken: cancellationToken);
			if (actor == null || !actor.IsActive || actor.TenantId != tenantId)
				throw new AbpAuthorizationException("People search requires an active school account.");
		}

		var limit = canReadStudents && canReadStaff ? 4 : 8;
		var studentMatches = canReadStudents
			? await students.SearchAsync(term, input.AcademicYearId, limit + 1, cancellationToken) : [];
		var staffMatches = canReadStaff ? await staff.SearchAsync(term, limit + 1, cancellationToken) : [];
		return new(studentMatches.Take(limit).ToArray(), staffMatches.Take(limit).ToArray(),
			studentMatches.Count > limit, staffMatches.Count > limit);
	}
}
