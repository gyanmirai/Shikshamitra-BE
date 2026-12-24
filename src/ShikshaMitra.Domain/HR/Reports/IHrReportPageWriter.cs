using System.Collections.Generic;
using System.Threading.Tasks;

namespace ShikshaMitra.HR.Reports;

public interface IHrReportPageWriter
{
	Task WriteBatchAsync(IReadOnlyList<HrReportRunPage> pages);
}
