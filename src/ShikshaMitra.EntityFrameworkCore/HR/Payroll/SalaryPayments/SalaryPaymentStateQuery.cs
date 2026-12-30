using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Payroll.SalaryPayments;

public sealed class SalaryPaymentStateQuery(IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: ISalaryPaymentStateQuery, ITransientDependency
{
	public async Task<IQueryable<SalaryPaymentState>> QueryAsync(string month)
	{
		var school = tenant.Id ?? throw new AbpAuthorizationException();
		var db = await contexts.GetDbContextAsync();
		// ExtraProperties stores the versioned exception list as one JSON string. A pending
		// follow-up does not erase the last confirmed payment's date or reference.
		if (db.Database.IsNpgsql())
			return db.Database.SqlQuery<SalaryPaymentState>($"""
				SELECT s."Id" AS "SlipId", history -> -1 ->> 'Kind' AS "Kind",
					history -> -1 ->> 'Resolution' AS "Resolution",
					(confirmed ->> 'PaidAt')::timestamptz AS "ConfirmedAt",
					(confirmed ->> 'Id')::uuid AS "ConfirmationId",
					confirmed ->> 'ProtectedReference' AS "ProtectedReference"
				FROM "HR_SalarySlips" s
				CROSS JOIN LATERAL (SELECT (s."ExtraProperties"::jsonb ->> 'SalaryPaymentExceptionsV1')::jsonb AS history) h
				CROSS JOIN LATERAL (SELECT jsonb_path_query_array(history, '$[*] ? (@.Resolution == "CONFIRMED")') -> -1 AS confirmed) c
				WHERE s."TenantId" = {school} AND s."MonthYear" = {month} AND NOT s."IsDeleted"
					AND s."ExtraProperties"::jsonb ? 'SalaryPaymentExceptionsV1'
				""");
		return db.Database.SqlQuery<SalaryPaymentState>($"""
			SELECT "Id" AS "SlipId", json_extract(history, '$[#-1].Kind') AS "Kind",
				json_extract(history, '$[#-1].Resolution') AS "Resolution",
				json_extract(confirmed, '$.PaidAt') AS "ConfirmedAt",
				json_extract(confirmed, '$.Id') AS "ConfirmationId",
				json_extract(confirmed, '$.ProtectedReference') AS "ProtectedReference"
			FROM (
				SELECT *, (SELECT value FROM json_each(history) WHERE json_extract(value, '$.Resolution') = 'CONFIRMED'
					ORDER BY key DESC LIMIT 1) AS confirmed
				FROM (SELECT "Id", json_extract("ExtraProperties", '$.SalaryPaymentExceptionsV1') AS history
					FROM "HR_SalarySlips" WHERE "TenantId" = {school} AND "MonthYear" = {month} AND NOT "IsDeleted")
				WHERE history IS NOT NULL
			)
			""");
	}
}
