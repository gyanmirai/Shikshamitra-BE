using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

/// <summary>Validate the complete batch once and return only the fields used to choose staff for a return.</summary>
public sealed class PayrollReturnRosterReader(
	PayrollApprovalAccess access,
	PayrollSubmissionReader reader,
	IPayrollInputRevisionStore revisions) : ITransientDependency
{
	internal async Task<PayrollReturnRosterDto> GetAsync(Guid id, int version)
	{
		var batch = await reader.GetBatchAsync(id);
		var rows = await reader.ReadRowsAsync(batch);
		var setting = await access.ReadSettingsAsync();
		var roles = await reader.ReadRolesAsync(batch, setting, rows);
		if (!roles.Approver) throw new AbpAuthorizationException();
		if (batch.State != PayrollSubmission.Pending || batch.Version != version)
			throw new BusinessException("PAYROLL_SUBMISSION_VERSION_CONFLICT");

		var verified = new List<PayrollReturnStaffDto>(batch.StaffCount);
		var stale = await reader.ReadStaleAsync([batch], rows, await revisions.ReadMonthAsync(batch.Month), verified);
		if (stale.Contains(batch.Id) || verified.Count != batch.StaffCount)
			throw new BusinessException("PAYROLL_SUBMISSION_VERSION_CONFLICT");
		var current = await reader.DescribeAsync(batch, roles, setting, stale: false);
		if (!current.AllowedActions.Contains("return")) throw new AbpAuthorizationException();
		var sections = batch.GetProperty<string>("StaffSections") is { } routing
			? JsonSerializer.Deserialize<Dictionary<Guid, Guid>>(routing) : null;
		var names = new Dictionary<Guid, string>();
		if (sections != null)
		{
			var ids = rows.Select(x => sections.GetValueOrDefault(x.EmployeeId))
				.Where(x => x != Guid.Empty).Distinct().ToArray();
			foreach (var stage in await access.GetReviewSectionsAsync(ids)) names[stage.Id] = stage.Name;
		}

		var members = rows.Select(x => x.EmployeeId).ToHashSet();
		if (verified.Any(x => !members.Remove(x.EmployeeId)) || members.Count != 0)
			throw new AbpAuthorizationException();
		var items = verified.Select(item =>
		{
			var stage = sections?.GetValueOrDefault(item.EmployeeId) ?? Guid.Empty;
			return stage == Guid.Empty ? item : item with
			{
				ReviewSectionId = stage,
				ReviewSectionName = names.GetValueOrDefault(stage)
			};
		});
		return new(new(current.Id, current.Version, current.StaffCount, current.State, current.IsStale, current.AllowedActions),
			items.OrderBy(x => x.EmployeeName).ThenBy(x => x.EmployeeId).ToList(), verified.Count);
	}
}
