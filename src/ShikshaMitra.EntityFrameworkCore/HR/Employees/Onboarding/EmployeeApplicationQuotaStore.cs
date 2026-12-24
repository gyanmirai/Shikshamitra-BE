using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees.Onboarding;

public sealed class EmployeeApplicationQuotaStore(
	ICurrentTenant tenant, IUnitOfWorkManager units, IDbContextProvider<ShikshaMitraDbContext> contexts)
	: IEmployeeApplicationQuotaStore, ITransientDependency
{
	// Keep cleanup in a separate autocommit statement so concurrent refreshes never
	// hold a cleanup lock while waiting to acquire their own expired address.
	private const string PrunePostgres = """
		DELETE FROM "HR_EmployeeApplicationQuotas" WHERE "AddressKey" IN (
			SELECT "AddressKey" FROM "HR_EmployeeApplicationQuotas"
			WHERE "ExpiresAt" <= floor(extract(epoch FROM statement_timestamp()))::bigint
			ORDER BY "ExpiresAt" LIMIT 8 FOR UPDATE SKIP LOCKED
		)
		""";

	private const string Postgres = """
		INSERT INTO "HR_EmployeeApplicationQuotas" AS q ("AddressKey", "ExpiresAt", "Attempts")
		VALUES ({0}, floor(extract(epoch FROM statement_timestamp()))::bigint + 60, 1)
		""";

	private const string Sqlite = """
		INSERT INTO "HR_EmployeeApplicationQuotas" AS q ("AddressKey", "ExpiresAt", "Attempts")
		VALUES ({0}, unixepoch() + 60, 1)
		""";

	private const string ApplyWindow = """

		ON CONFLICT ("AddressKey") DO UPDATE SET
			"Attempts" = CASE WHEN q."ExpiresAt" <= excluded."ExpiresAt" - 60 THEN 1 ELSE q."Attempts" + 1 END,
			"ExpiresAt" = CASE WHEN q."ExpiresAt" <= excluded."ExpiresAt" - 60 THEN excluded."ExpiresAt" ELSE q."ExpiresAt" END
		WHERE q."Attempts" < 30 OR q."ExpiresAt" <= excluded."ExpiresAt" - 60
		""";

	public async Task<bool> TryAcquireAsync(string addressKey, CancellationToken cancellationToken)
	{
		// Attempts count even if the request fails validation or its business transaction rolls back.
		using var host = tenant.Change(null);
		using var unit = units.Begin(requiresNew: true, isTransactional: false);
		var db = await contexts.GetDbContextAsync();
		var sql = db.Database.IsNpgsql() ? Postgres + ApplyWindow : Sqlite + ApplyWindow;
		var acquired = await db.Database.ExecuteSqlRawAsync(sql, [addressKey], cancellationToken);
		if (acquired == 1 && db.Database.IsNpgsql())
			await db.Database.ExecuteSqlRawAsync(PrunePostgres, cancellationToken);
		await unit.CompleteAsync(cancellationToken);
		return acquired == 1;
	}
}
