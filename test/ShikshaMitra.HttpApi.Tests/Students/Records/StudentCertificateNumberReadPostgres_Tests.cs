using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

public sealed partial class StudentRecordsApplicationPostgres_Tests
{
	[StudentRecordsApplicationPostgresFact]
	public async Task Certificate_number_reader_preserves_legacy_sequencing_in_Postgres()
	{
		await InTenantAsync(async services =>
		{
			var prefix = $"TEST-{Guid.NewGuid():N}-";
			var student = new Student(Guid.NewGuid(), TenantId, "Certificate", null, "Number", factory.SeededAcademicYearId,
				factory.SeededBoardId, factory.SeededMediumId, factory.SeededMediumStageId, factory.SeededStandardId);
			await services.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
			var reader = services.GetRequiredService<IStudentCertificateNumberReader>();
			(await reader.GetHighestSequenceAsync(StudentCertificateType.Bonafide, prefix)).ShouldBe(0);
			var certificates = services.GetRequiredService<IRepository<StudentCertificate, Guid>>();
			foreach (var suffix in new[] { "000010", "000099", "1000000", " +1000001 ", "invalid", "99999999999999" })
			{
				await certificates.InsertAsync(new StudentCertificate(Guid.NewGuid(), TenantId, student.Id, prefix + suffix,
					StudentCertificateType.Bonafide, DateTimeOffset.UtcNow, null, StudentCertificateStatus.Generated, "{}", "{}"), true);
			}
			(await reader.GetHighestSequenceAsync(StudentCertificateType.Bonafide, prefix)).ShouldBe(1000001);
			return true;
		});
	}
}
