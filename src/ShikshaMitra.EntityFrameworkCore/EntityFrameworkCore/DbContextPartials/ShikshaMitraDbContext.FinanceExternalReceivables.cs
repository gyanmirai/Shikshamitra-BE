using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Finance.ExternalReceivables;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	public DbSet<FinanceExternalReceivableSourceLink> FinanceExternalReceivableSourceLinks => Set<FinanceExternalReceivableSourceLink>();
	public DbSet<FinanceExternalReceivableCommand> FinanceExternalReceivableCommands => Set<FinanceExternalReceivableCommand>();
	public DbSet<FinanceExternalSettlementPolicy> FinanceExternalSettlementPolicies => Set<FinanceExternalSettlementPolicy>();
	public DbSet<FinanceExternalWaiverRequest> FinanceExternalWaiverRequests => Set<FinanceExternalWaiverRequest>();
	public DbSet<FinanceChargeWaiverReversal> FinanceChargeWaiverReversals => Set<FinanceChargeWaiverReversal>();
}
