using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.Records;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.EntityFrameworkCore.Students.Records;

[ExposeServices(typeof(IStudentRecordTransitionDueReader))]
public class EfCoreStudentRecordTransitionDueReader(IDbContextProvider<ShikshaMitraDbContext> provider)
	: IStudentRecordTransitionDueReader, ITransientDependency
{
	public async Task<List<StudentRecordTransitionDueItem>> GetDueAsync(DateTime today, int limit)
	{
		var db = await provider.GetDbContextAsync();
		// Rank due rows within each school before applying the global limit. A blocked Held
		// row becomes eligible again only after the blocking sibling leaves its pending/error state.
		return await db.Database.SqlQuery<StudentRecordTransitionDueItem>($"""
			SELECT "Id", "TenantId"
			FROM (
				SELECT item."Id", item."TenantId", item."EffectiveDate",
					ROW_NUMBER() OVER (PARTITION BY item."TenantId" ORDER BY item."EffectiveDate", item."Id") AS "TenantRank"
				FROM "AppStudentRecordTransitions" item
				WHERE NOT item."IsDeleted" AND item."TenantId" IS NOT NULL AND item."Outcome" IN ('Withdraw', 'Transfer', 'Graduate', 'Correction') AND (
					item."Status" = 'Approved' OR (item."Status" = 'Scheduled' AND item."EffectiveDate" <= {today})
					OR (item."Status" = 'Held' AND NOT EXISTS (
						SELECT 1 FROM "AppStudentRecordTransitions" sibling
						WHERE sibling."TenantId" = item."TenantId" AND sibling."BatchId" = item."BatchId"
							AND sibling."Id" <> item."Id" AND NOT sibling."IsDeleted"
							AND sibling."Outcome" IN ('Withdraw', 'Transfer', 'Graduate', 'Correction')
							AND (sibling."Status" IN ('Submitted', 'Rejected', 'Cancelled', 'Exception')
								OR (sibling."Status" = 'Scheduled' AND sibling."EffectiveDate" > {today}))
					))
				)
			) ranked
			ORDER BY "TenantRank", "EffectiveDate", "Id"
			LIMIT {limit}
			""").ToListAsync();
	}
}
