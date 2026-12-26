using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.EntityFrameworkCore.Students.Records;

[ExposeServices(typeof(IStudentCertificateNumberReader))]
public class EfCoreStudentCertificateNumberReader(IDbContextProvider<ShikshaMitraDbContext> provider, ICurrentTenant tenant)
	: IStudentCertificateNumberReader, ITransientDependency
{
	public async Task<int> GetHighestSequenceAsync(StudentCertificateType certificateType, string prefix)
	{
		var db = await provider.GetDbContextAsync();
		if (db.Database.IsNpgsql())
		{
			// Parse legacy suffixes safely and return one scalar, without transferring certificate history.
			return await db.Database.SqlQuery<int>($"""
				SELECT COALESCE(MAX(CASE WHEN sequence BETWEEN -2147483648 AND 2147483647
					THEN sequence::integer ELSE 0 END), 0) AS "Value"
				FROM (
					SELECT CASE WHEN suffix ~ '^[+-]?[0-9]+$' THEN suffix::numeric ELSE 0 END AS sequence
					FROM (
						SELECT btrim(substring("CertificateNumber" FROM char_length({prefix}) + 1),
							' ' || chr(9) || chr(10) || chr(11) || chr(12) || chr(13)) AS suffix
						FROM "AppStudentCertificates"
						WHERE "TenantId" IS NOT DISTINCT FROM CAST({tenant.Id} AS uuid)
							AND "CertificateType" = {(int)certificateType} AND NOT "IsDeleted"
							AND starts_with("CertificateNumber", {prefix})
					) candidates
				) sequences
				""").SingleAsync();
		}

		// Providers used by local tests retain the same parsing without buffering all rows.
		int? max = null;
		await foreach (var number in db.Set<StudentCertificate>().AsNoTracking()
			.Where(x => x.TenantId == tenant.Id && x.CertificateType == certificateType && x.CertificateNumber.StartsWith(prefix))
			.Select(x => x.CertificateNumber).AsAsyncEnumerable())
		{
			var sequence = int.TryParse(number[prefix.Length..], out var value) ? value : 0;
			max = max.HasValue ? Math.Max(max.Value, sequence) : sequence;
		}
		return max ?? 0;
	}
}
