using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;

namespace ShikshaMitra.Employees;

public partial class EfCoreEmployeeRepository
{
	public async Task<(bool Pan, bool Adhar)> FindDuplicateIdentifiersAsync(
		Guid? tenantId, string? pan, string? adhar, Guid? excludeEmployeeId, CancellationToken cancellationToken = default)
	{
		var panKey = string.IsNullOrWhiteSpace(pan) ? null : EmployeeFieldProtection.PanLookup(tenantId, pan);
		var adharKey = string.IsNullOrWhiteSpace(adhar) ? null : EmployeeFieldProtection.AdharLookup(tenantId, adhar);
		if (panKey == null && adharKey == null) return (false, false);

		var matches = await (await GetDbSetAsync()).AsNoTracking()
			.Where(e => e.TenantId == tenantId && !e.IsDeleted && !e.HasSubsequentEmployment && e.Id != excludeEmployeeId)
			.Where(e => EF.Property<string>(e, "PanLookup") == panKey || EF.Property<string>(e, "AdharLookup") == adharKey)
			.Select(e => new
			{
				Pan = EF.Property<string>(e, "PanLookup") == panKey,
				Adhar = EF.Property<string>(e, "AdharLookup") == adharKey
			})
			.ToListAsync(cancellationToken);
		return (matches.Any(x => x.Pan), matches.Any(x => x.Adhar));
	}
}
