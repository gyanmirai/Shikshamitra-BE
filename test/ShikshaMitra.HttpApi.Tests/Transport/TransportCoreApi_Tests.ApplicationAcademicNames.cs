using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Transport_applications_return_academic_names_for_new_and_existing_requests()
	{
		var mediumId = Factory.SeededMediumId;
		var student = await CreateTransportPassengerAsync();
		var stop = (await CreateStopAsync(mediumId, UniqueName("Academic name stop"), "Passenger")).Data!;
		string className;
		string divisionName;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			className = (await services.GetRequiredService<IRepository<Standard, Guid>>().GetAsync(Factory.SeededStandardId)).Name;
			divisionName = (await services.GetRequiredService<IRepository<Division, Guid>>().GetAsync(Factory.SeededDivisionId)).Name;
			await uow.CompleteAsync();
		}

		var candidates = await GetAndReadAsync<Result<PagedResultDto<TransportMemberCandidateDto>>>(
			$"/api/transport/member-candidates?academicMediumId={mediumId}&memberType={(int)TransportMemberType.Student}&search={Uri.EscapeDataString(student.FirstName)}");
		var candidate = candidates.Data!.Items.Single(item => item.SourceId == student.Id);
		candidate.ClassName.ShouldBe(className);
		candidate.DivisionName.ShouldBe(divisionName);

		var application = await CreateTransportApplicationAsync(mediumId, new CreateUpdateTransportApplicationDto
		{
			ApplicationType = TransportApplicationType.NewEnrollment,
			MemberType = TransportMemberType.Student,
			StudentId = student.Id,
			RequestedStopId = stop.Id,
			PickupType = "Pickup",
			Description = "Academic display names"
		});
		application.ClassName.ShouldBe(className);
		application.DivisionName.ShouldBe(divisionName);

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var repository = services.GetRequiredService<IRepository<TransportApplication, Guid>>();
			var stored = await repository.GetAsync(application.Id);
			stored.ApplicantClassName.ShouldBe(className);
			stored.ApplicantDivisionName.ShouldBe(divisionName);
			stored.UpdateApplicantSnapshot(stored.ApplicantName, stored.ApplicantCode, stored.ApplicantRole,
				Factory.SeededStandardId.ToString(), Factory.SeededDivisionId.ToString(), stored.ApplicantPhoneNo, stored.ApplicantPhotoUrl);
			await repository.UpdateAsync(stored);
			await uow.CompleteAsync();
		}

		var result = await GetAndReadAsync<Result<TransportApplicationListResultDto>>(
			$"/api/transport/applications?academicMediumId={mediumId}&search={Uri.EscapeDataString(student.FirstName)}");
		var row = result.Data!.Items.Single(item => item.Id == application.Id);
		row.ClassName.ShouldBe(className);
		row.DivisionName.ShouldBe(divisionName);
		result.Data.StatusCounts[(int)TransportApplicationStatus.Pending].ShouldBeGreaterThan(0L);
		result.Data.StatusCounts.Values.Sum().ShouldBe(result.Data.TotalCount);
		var filtered = await GetAndReadAsync<Result<TransportApplicationListResultDto>>(
			$"/api/transport/applications?academicMediumId={mediumId}&search={Uri.EscapeDataString(student.FirstName)}&applicationStatus={(int)TransportApplicationStatus.Approved}&pageSize=1");
		filtered.Data!.Items.ShouldNotContain(item => item.Id == application.Id);
		filtered.Data.StatusCounts.ShouldBe(result.Data.StatusCounts);
		filtered.Data.TotalCount.ShouldBe(result.Data.StatusCounts.GetValueOrDefault((int)TransportApplicationStatus.Approved));

		var detail = await GetAndReadAsync<Result<TransportApplicationDto>>(
			$"/api/transport/applications/{application.Id}?academicMediumId={mediumId}");
		detail.Data!.ClassName.ShouldBe(className);
		detail.Data.DivisionName.ShouldBe(divisionName);
	}
}
