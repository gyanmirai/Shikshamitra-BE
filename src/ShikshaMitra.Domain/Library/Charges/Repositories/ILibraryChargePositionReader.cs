using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Finance.ExternalReceivables;
using ShikshaMitra.Security.UserScope;

namespace ShikshaMitra.Library.Charges;

public interface ILibraryChargePositionReader
{
	Task<(UserScopeContext Scope, IQueryable<FinanceExternalPositionQueryRow>? Positions)> GetDashboardQueryAsync(
		Guid? academicYearId, CancellationToken cancellationToken = default);

	Task<IQueryable<Guid>> GetReadableSourceIdsAsync(
		LibraryChargePositionReadInput input, CancellationToken cancellationToken = default);
	Task<IQueryable<FinanceExternalPositionQueryRow>> GetQueryAsync(
		LibraryChargePositionReadInput input, CancellationToken cancellationToken = default);
	Task<IReadOnlyList<FinanceExternalSourcePosition>> ReadAsync(
		LibraryChargePositionReadInput input, CancellationToken cancellationToken = default);
}
