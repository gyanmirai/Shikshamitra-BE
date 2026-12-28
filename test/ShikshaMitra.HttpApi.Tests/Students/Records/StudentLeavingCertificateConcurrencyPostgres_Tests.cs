using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Students.Records;

public sealed partial class StudentRecordsApplicationPostgres_Tests
{
	[StudentRecordsApplicationPostgresFact]
	public async Task Leaving_certificate_concurrent_original_requests_for_same_exit_commit_only_one()
	{
		var fixture = await InTenantAsync(async services =>
		{
			var student = new Student(Guid.NewGuid(), TenantId, "Certificate", null, "Concurrency", factory.SeededAcademicYearId,
				factory.SeededBoardId, factory.SeededMediumId, factory.SeededMediumStageId, factory.SeededStandardId,
				factory.SeededDivisionId, status: StudentLifeCycleStatusEnum.Enrolled);
			await services.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
			var enrollment = StudentEnrollment.Create(Guid.NewGuid(), TenantId, student.Id, factory.SeededAcademicYearId,
				factory.SeededStandardId, factory.SeededDivisionId);
			await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertAsync(enrollment, true);
			var batch = new StudentRecordTransitionBatch(Guid.NewGuid(), TenantId, factory.SeededAcademicYearId, Guid.NewGuid().ToString("N"), "{}", "[]");
			await services.GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>().InsertAsync(batch, true);
			var exit = new StudentRecordTransition(Guid.NewGuid(), TenantId, batch.Id, student.Id, factory.SeededAcademicYearId,
				enrollment.Id, "Withdraw", "Verified exit for concurrent issuance", new DateTime(2026, 6, 20), "{}", "{}", null,
				StudentRecordsPolicy.Starter().ToJson(), "[]", Guid.Parse(TestAuthHandler.TestUserId), approvalStageCount: 0);
			await services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>().InsertAsync(exit, true);
			return (StudentId: student.Id, ExitId: exit.Id);
		});
		const string route = "/api/students/records/certificates";
		// The requests use distinct issue years and keys, so certificate-number uniqueness alone cannot stop them.
		var commands = Enumerable.Range(2026, 2).Select(year => new CreateStudentCertificateDto
		{
			StudentId = fixture.StudentId, CertificateType = StudentCertificateType.Leaving, TransitionId = fixture.ExitId,
			IssueDate = new DateTimeOffset(year, 6, 20, 0, 0, 0, TimeSpan.Zero), IdempotencyKey = Guid.NewGuid().ToString("N")
		}).ToArray();
		factory.Barrier.Arm("INSERT INTO \"AppStudentCertificates\"");
		var pending = commands.Select(command => Client.PostAsJsonAsync(route, command, JsonOptions)).ToArray();
		try { await factory.Barrier.Reached.WaitAsync(TimeSpan.FromSeconds(30)); }
		finally { factory.Barrier.Release(); }
		var responses = await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(60));
		try
		{
			factory.Barrier.Connections.Count.ShouldBe(2);
			factory.Barrier.ProviderFailures.Keys.ShouldContain("40001");
			responses.Count(response => response.StatusCode == HttpStatusCode.OK).ShouldBe(1);
			var winner = Array.FindIndex(responses, response => response.StatusCode == HttpStatusCode.OK);
			responses[1 - winner].StatusCode.ShouldBe(HttpStatusCode.BadRequest, await responses[1 - winner].Content.ReadAsStringAsync());
			(await responses[1 - winner].Content.ReadAsStringAsync()).ShouldContain("Students:Records:LeavingOriginalAlreadyIssued");
			var issued = (await responses[winner].Content.ReadFromJsonAsync<Result<StudentCertificateResponseDto>>(JsonOptions))!.Data!;
			var replay = await PostResultAsync<StudentCertificateResponseDto>(Client, route, commands[winner]);
			replay.CertificateId.ShouldBe(issued.CertificateId);
			await InTenantAsync(async services =>
			{
				var certificates = await services.GetRequiredService<IRepository<StudentCertificate, Guid>>().GetListAsync(row =>
					row.TenantId == TenantId && row.StudentId == fixture.StudentId && row.TransitionId == fixture.ExitId);
				certificates.ShouldHaveSingleItem().Id.ShouldBe(issued.CertificateId!.Value);
				var events = await services.GetRequiredService<IRepository<StudentRecordDocumentEvent, Guid>>().GetListAsync(row => row.StudentId == fixture.StudentId);
				events.Count.ShouldBe(1);
				return true;
			});
		}
		finally { foreach (var response in responses) response.Dispose(); }
	}
}
