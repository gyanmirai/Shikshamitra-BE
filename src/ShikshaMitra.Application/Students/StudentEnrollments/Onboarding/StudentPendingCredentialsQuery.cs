using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Students.Portal;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

/// <summary>Share saved-owner and reused-guardian rules without activating onboarding write services for analytics.</summary>
[RemoteService(false)]
public class StudentPendingCredentialsQuery(IRepository<StudentCredentialEmailRequest, Guid> emailRequests) : ApplicationService
{
	private StudentSiblingParentService SiblingParents => LazyServiceProvider.LazyGetRequiredService<StudentSiblingParentService>();

	internal async Task<IQueryable<StudentOnboardingCase>> FilterAsync(IQueryable<StudentOnboardingCase> query)
	{
		var scoped = await AsyncExecuter.ToListAsync(query);
		var caseIds = scoped.Select(c => c.Id).ToArray();
		var pending = new HashSet<Guid>();
		var emails = await emailRequests.GetListAsync(e => Enumerable.Contains(caseIds, e.CaseId));
		var pendingEmails = emails.Where(email => email.Status != "Sent" && email.RequiresSavedOwnerValidation()).ToLookup(email => email.CaseId);
		var parentFlows = new Lazy<Task<StudentSiblingParentService.ParentFlowReadContext>>(() => SiblingParents.ReadParentFlowsAsync(scoped));
		foreach (var item in scoped)
		{
			var requests = pendingEmails[item.Id];
			if (!requests.Any()) continue;
			if (requests.Any(email => email.AccountType != "guardian") || !SiblingParents.WasReused(item))
			{
				pending.Add(item.Id);
				continue;
			}
			if (!StudentSiblingParentService.HasOnboardingConfirmation(item) && !(await parentFlows.Value).IsParentFlow(item))
				pending.Add(item.Id);
		}
		var ids = pending.ToArray();
		return query.Where(c => Enumerable.Contains(ids, c.Id));
	}
}
