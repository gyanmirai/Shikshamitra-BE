using System;
using System.Data;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Records;

public sealed partial class StudentRecordsApplicationPostgres_Tests
{
	[StudentRecordsApplicationPostgresFact]
	public async Task Inquiry_reference_postgres_concurrent_creates_preserve_offering_and_allocate_distinct_numbers()
	{
		var offering = await SeedAdmissionReturnConcurrencyOfferingAsync(factory.SeededAcademicYearId, AdmissionEntryMode.Inquiry);
		var year = DateTime.UtcNow.Year;
		const string route = "/api/student/enrollment/admissions/inquiries";
		Client.Timeout = TimeSpan.FromMinutes(5);
		Client.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		var sequenceBefore = await InTenantAsync(async services => await services.GetRequiredService<IAdmissionReferenceSequenceRepository>()
			.FindAsync(row => row.StoredTenantId == TenantId && row.Year == year && row.Kind == AdmissionReferenceKind.Inquiry));
		sequenceBefore.ShouldBeNull("The isolated fixture must start with an unallocated inquiry sequence.");

		async Task<AdmissionInquiryDto[]> SubmitPairAsync(int offset, bool synchronize)
		{
			if (synchronize) factory.Barrier.Arm("INSERT INTO \"AppAdmissionReferenceSequences\"", IsolationLevel.ReadCommitted);
			var requests = Enumerable.Range(offset, 2).Select(i => Client.PostAsJsonAsync(route, new CreateAdmissionInquiryDto
			{
				AdmissionCycleId = offering.AdmissionCycleId, AdmissionOfferingId = offering.Id,
				BoardId = offering.BoardId, MediumId = offering.MediumId, StandardId = offering.StandardId,
				ApplicantName = $"Provider inquiry {i}", ApplicantFirstName = $"Provider inquiry {i}",
				GuardianFirstName = $"Provider parent {i}", Phone = $"99000100{i:D2}", GuardianPhone = $"99000100{i:D2}",
				GuardianEmail = $"inquiry-{i}@example.test"
			}, JsonOptions)).ToArray();
			var all = Task.WhenAll(requests);
			if (synchronize)
			{
				try { await Task.WhenAny(factory.Barrier.Reached, all).WaitAsync(TimeSpan.FromMinutes(3)); }
				finally { factory.Barrier.Release(); }
			}
			var responses = await all.WaitAsync(TimeSpan.FromMinutes(4));
			try
			{
				var created = new AdmissionInquiryDto[responses.Length];
				for (var i = 0; i < responses.Length; i++)
				{
					responses[i].StatusCode.ShouldBe(HttpStatusCode.OK, await responses[i].Content.ReadAsStringAsync());
					created[i] = (await responses[i].Content.ReadFromJsonAsync<Result<AdmissionInquiryDto>>(JsonOptions))!.Data!;
				}
				return created;
			}
			finally { foreach (var response in responses) response.Dispose(); }
		}

		var first = await SubmitPairAsync(1, synchronize: true);
		factory.Barrier.Connections.Count.ShouldBe(2);
		factory.Barrier.ProviderFailures.ShouldBeEmpty();
		var second = await SubmitPairAsync(3, synchronize: false);
		var created = first.Concat(second).ToArray();
		created.Select(row => row.InquiryNumber).Order().ShouldBe(Enumerable.Range(1, 4)
			.Select(i => AdmissionReferenceNumber.Format(AdmissionReferenceKind.Inquiry, year, i)));
		created.Select(row => row.FamilyId).Distinct().Count().ShouldBe(4);
		var familyIds = created.Select(item => item.FamilyId!.Value).ToArray();
		await InTenantAsync(async services =>
		{
			var inquiries = await services.GetRequiredService<IRepository<AdmissionInquiry, Guid>>()
				.GetListAsync(row => row.AdmissionOfferingId == offering.Id);
			inquiries.Select(row => row.Id).Order().ShouldBe(created.Select(row => row.Id).Order());
			var families = await services.GetRequiredService<IRepository<AdmissionFamily, Guid>>()
				.GetListAsync(row => Enumerable.Contains(familyIds, row.Id));
			families.Select(row => row.FamilyNumber).Distinct().Count().ShouldBe(4);
			var sequences = services.GetRequiredService<IAdmissionReferenceSequenceRepository>();
			(await sequences.GetAsync(row => row.StoredTenantId == TenantId && row.Year == year && row.Kind == AdmissionReferenceKind.Inquiry)).NextValue.ShouldBe(5);
			return true;
		});
		using (var scope = factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantId))
		using (scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true))
		{
			(await scope.ServiceProvider.GetRequiredService<IAdmissionReferenceSequenceRepository>()
				.IncrementAndGetAsync(year, AdmissionReferenceKind.Inquiry)).ShouldBe(5);
		}
		(await InTenantAsync(services => services.GetRequiredService<IAdmissionReferenceSequenceRepository>()
			.IncrementAndGetAsync(year, AdmissionReferenceKind.Inquiry))).ShouldBe(5);
		using (var scope = factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.NewGuid()))
		using (var work = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true))
		{
			(await scope.ServiceProvider.GetRequiredService<IAdmissionReferenceSequenceRepository>()
				.IncrementAndGetAsync(year, AdmissionReferenceKind.Inquiry)).ShouldBe(1);
			await work.CompleteAsync();
		}
	}
}
