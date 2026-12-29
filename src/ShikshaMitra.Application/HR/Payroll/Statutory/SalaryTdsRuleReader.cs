using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.HR.Payroll.Statutory;

public sealed class SalaryTdsRuleReader(IReadOnlyRepository<SalaryTdsRule, Guid> rules, IAsyncQueryableExecuter queries)
	: ITransientDependency
{
	public async Task<SalaryTdsPolicy?> ReadAsync(int year, int month)
	{
		var start = new DateOnly(year, month, 1);
		var taxYear = SalaryTdsReview.TaxYear(year, month);
		var selected = await queries.FirstOrDefaultAsync((await rules.GetQueryableAsync())
			.Where(x => x.TaxYear == taxYear && x.EffectiveFrom <= start)
			.OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.Version));
		// Never silently reuse an old year's schedule or a superseded revision.
		return selected?.Read();
	}
}
