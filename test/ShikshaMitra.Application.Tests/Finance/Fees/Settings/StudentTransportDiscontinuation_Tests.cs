using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Audit;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Transport;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Timing;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class FeeStructureAppService_CollectionPolicy_Tests
{
	[Fact]
	public async Task Transport_discontinuation_cancels_only_unpaid_future_dues_and_ends_membership_after_last_service_day()
	{
		using var reviewer = Reviewer();
		using var tenant = _currentTenant.Change(TestTenantId);
		var clock = (FeeStructurePolicyTestModule.FixtureClock)GetRequiredService<IClock>();
		var (input, feeHeadId) = await VariableAssignmentAsync(variable: true, optional: true, addAdditionalHead: true,
			monthlyTerm: true, admissionCutoffAction: "HalfCharge", transportHead: true);
		var finance = GetRequiredService<IStudentFeeStructureAppService>();
		input.PreviewToken = (await finance.PreviewAsync(input)).PreviewToken;
		var financeAssignment = await finance.AssignAsync(input);
		var approved = await RecordTransportFeeRequestAsync(input.StudentId, input.AcademicYearId, new(2025, 11, 1), 200m);
		var routes = GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>();
		var source = await routes.GetAsync(approved.AssignmentId);
		var members = GetRequiredService<IRepository<TransportMember, Guid>>();
		var member = new TransportMember(source.MemberId, TestTenantId, source.AcademicMediumId, TransportMemberType.Student,
			input.StudentId, null, "Transport student", null, null, null, null, null, null, null);
		member.SetAcademicYear(input.AcademicYearId);
		member.Activate(source.RouteId, source.StopId, source.EffectiveFrom, null);
		await members.InsertAsync(member, autoSave: true);
		var eligibility = new StudentRecordLegacyOverride(Guid.NewGuid(), TestTenantId, input.StudentId, TestUserId,
			"Verified historical enrollment for the Transport fixture", null);
		eligibility.Decide(Guid.NewGuid(), true, "Reviewed fixture", clock.Now);
		await GetRequiredService<IRepository<StudentRecordLegacyOverride, Guid>>().InsertAsync(eligibility, autoSave: true);
		var additionalDetails = GetRequiredService<IRepository<StudentAdditionalDetail, Guid>>();
		var additional = new StudentAdditionalDetail(input.StudentId, TestTenantId, null, null, null, "", null, null)
			{ IsTransportMember = true };
		await additionalDetails.InsertAsync(additional, autoSave: true);
		var seatId = await SeedTransportDiscontinuationSeatAsync(source, input.AcademicYearId);
		var feeSync = GetRequiredService<TransportStudentFeeSyncJob>();
		await feeSync.ExecuteAsync(approved);
		(await GetRequiredService<TransportStudentFeeSyncStatusReader>().GetAsync([source.Id]))[source.Id].State.ShouldBe("Applied");

		var dues = GetRequiredService<IRepository<DueFee, Guid>>();
		var transportDues = (await dues.GetListAsync(row => row.StudentId == input.StudentId && row.FeeHeadId == feeHeadId))
			.OrderBy(row => row.CoverageStartDate).ToArray();
		transportDues.Length.ShouldBe(5);
		var lastDay = new DateOnly(2025, 11, 15);
		clock.Current = new(2025, 11, 10, 10, 0, 0);
		var action = GetRequiredService<ITransportStudentDiscontinuationAppService>();
		var request = new TransportDiscontinuationInput(input.AcademicYearId, source.Id, lastDay, "Student changes travel arrangements", Guid.NewGuid());
		var originalPreview = await action.PreviewAsync(input.StudentId, request);
		originalPreview.CanConfirm.ShouldBeTrue();
		originalPreview.CancelledInstallmentCount.ShouldBe(4);
		originalPreview.RetainedInstallmentCount.ShouldBe(1); // Nov straddles the final service date.
		originalPreview.PreviewToken.ShouldNotBeNullOrWhiteSpace();

		transportDues[1].ApplyPayment(200m);
		transportDues[2].ApplyPayment(50m);
		await dues.UpdateManyAsync([transportDues[1], transportDues[2]], autoSave: true);
		var receipts = GetRequiredService<IRepository<FeeRecordMetadata, Guid>>();
		var allocations = GetRequiredService<IRepository<FeeCollectionDueFeeAllocation, Guid>>();
		var receiptRows = new[]
		{
			new FeeRecordMetadata(Guid.NewGuid(), TestTenantId, input.StudentId, input.AcademicYearId, 200, "DISCONTINUE-PAID", FeeCollectionStatus.Paid),
			new FeeRecordMetadata(Guid.NewGuid(), TestTenantId, input.StudentId, input.AcademicYearId, 50, "DISCONTINUE-PARTIAL", FeeCollectionStatus.Partial),
			new FeeRecordMetadata(Guid.NewGuid(), TestTenantId, input.StudentId, input.AcademicYearId, 25, "DISCONTINUE-PENDING", FeeCollectionStatus.InReconciliation)
		};
		for (var index = 0; index < receiptRows.Length; index++)
		{
			await receipts.InsertAsync(receiptRows[index], autoSave: true);
			await allocations.InsertAsync(new(Guid.NewGuid(), TestTenantId, receiptRows[index].Id, transportDues[index + 1].Id,
				(double)receiptRows[index].TotalPaidFee), autoSave: true);
		}
		var stale = await Should.ThrowAsync<BusinessException>(() => action.ConfirmAsync(input.StudentId, request with { PreviewToken = originalPreview.PreviewToken }));
		stale.Code.ShouldBe(TransportErrorCodes.DiscontinuationChanged);
		(await routes.GetAsync(source.Id)).EffectiveTo.ShouldBeNull();

		var reviewed = await action.PreviewAsync(input.StudentId, request);
		reviewed.CanConfirm.ShouldBeTrue();
		reviewed.FinanceStatus.ShouldBe("ReviewRequired");
		reviewed.CancelledInstallmentCount.ShouldBe(1);
		reviewed.CancelledAmount.ShouldBe(200m);
		reviewed.RetainedInstallmentCount.ShouldBe(4);
		reviewed.RetainedAmount.ShouldBe(800m);
		var command = request with { PreviewToken = reviewed.PreviewToken };
		var result = await action.ConfirmAsync(input.StudentId, command);
		result.PreviewToken.ShouldBeNull();
		result.EffectiveEndDate.ShouldBe(lastDay.AddDays(1));
		(await action.ConfirmAsync(input.StudentId, command)).ShouldBe(result);
		(await routes.GetAsync(source.Id)).EffectiveTo.ShouldBe(lastDay.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
		(await GetRequiredService<IRepository<TransportSeatAllocation, Guid>>().GetAsync(seatId)).EffectiveTo.ShouldBe(source.EffectiveFrom.AddDays(15));
		(await members.GetAsync(member.Id)).Status.ShouldBe(TransportMemberStatus.Active);
		(await additionalDetails.GetAsync(input.StudentId)).IsTransportMember.ShouldBe(true);
		var saved = (await dues.GetListAsync(row => row.StudentId == input.StudentId && row.FeeHeadId == feeHeadId))
			.OrderBy(row => row.CoverageStartDate).ToArray();
		saved.Select(row => row.PaidAmount).ShouldBe([0m, 200m, 50m, 0m, 0m]);
		saved.Take(4).ShouldAllBe(row => row.GetOptionalServiceCancellationId() == null && row.AdjustmentCreditAmount == 0m);
		saved[4].GetOptionalServiceCancellationId().ShouldBe(request.RequestId);
		saved[4].OutstandingAmount.ShouldBe(0m);
		foreach (var receipt in receiptRows)
		{
			var persisted = await receipts.GetAsync(receipt.Id);
			persisted.Status.ShouldBe(receipt.Status);
			persisted.TotalPaidFee.ShouldBe(receipt.TotalPaidFee);
			(await allocations.GetListAsync(row => row.FeeRecordMetadataId == receipt.Id)).ShouldHaveSingleItem().Amount.ShouldBe((double)receipt.TotalPaidFee);
		}
		var fee = await GetRequiredService<IRepository<StudentFeeStructure, Guid>>().GetAsync(financeAssignment.AssignmentId);
		fee.GetOptionalServiceEndDate(feeHeadId).ShouldBe(lastDay.AddDays(1));
		var audit = await GetRequiredService<IRepository<FinanceAuditEvent, Guid>>().GetAsync(request.RequestId);
		audit.Action.ShouldBe("transport_fee_discontinuation_review_required");
		(await finance.GetHistoryAsync(input.StudentId, new() { AcademicYearId = input.AcademicYearId })).Items
			.ShouldContain(row => row.Action == "Transport discontinued — Finance review required");

		var job = GetRequiredService<TransportDiscontinuationActivationJob>();
		var args = new TransportDiscontinuationActivationArgs(TestTenantId, source.Id, request.RequestId);
		clock.Current = lastDay.ToDateTime(new TimeOnly(10, 0));
		await Should.ThrowAsync<InvalidOperationException>(() => job.ExecuteAsync(args));
		(await members.GetAsync(member.Id)).Status.ShouldBe(TransportMemberStatus.Active);
		clock.Current = lastDay.AddDays(1).ToDateTime(new TimeOnly(10, 0));
		await job.ExecuteAsync(args);
		await job.ExecuteAsync(args);
		(await members.GetAsync(member.Id)).Status.ShouldBe(TransportMemberStatus.Inactive);
		(await additionalDetails.GetAsync(input.StudentId)).IsTransportMember.ShouldBe(false);
		var applications = GetRequiredService<ITransportApplicationAppService>();
		var nextRequest = await applications.CreateAsync(input.AcademicYearId, new CreateUpdateTransportApplicationDto
		{
			StudentId = input.StudentId, MemberType = TransportMemberType.Student, ApplicationType = TransportApplicationType.NewEnrollment, PickupType = "Pickup"
		});
		nextRequest.Status.ShouldBe(TransportApplicationStatus.Pending);
	}

	private async Task<Guid> SeedTransportDiscontinuationSeatAsync(TransportMemberRouteAssignment source, Guid yearId)
	{
		var stop = new TransportStop(source.StopId, TestTenantId, source.AcademicMediumId, "Fixture stop", "Fixture school", null, null, 1, null, null, null, null);
		stop.SetAcademicYear(yearId);
		await GetRequiredService<IRepository<TransportStop, Guid>>().InsertAsync(stop, autoSave: true);
		var route = new TransportRoute(source.RouteId, TestTenantId, source.AcademicMediumId, "Fixture route", "FIXTURE-ROUTE", "Both", 5,
			null, null, "Fixture stop", "School", null, null, null, null);
		route.SetAcademicYear(yearId);
		await GetRequiredService<IRepository<TransportRoute, Guid>>().InsertAsync(route, autoSave: true);
		var type = new TransportVehicleType(Guid.NewGuid(), TestTenantId, source.AcademicMediumId, "Fixture bus", null, null);
		type.SetAcademicYear(yearId);
		await GetRequiredService<IRepository<TransportVehicleType, Guid>>().InsertAsync(type, autoSave: true);
		var fuel = new TransportFuelType(Guid.NewGuid(), TestTenantId, source.AcademicMediumId, "Fixture fuel", null);
		fuel.SetAcademicYear(yearId);
		await GetRequiredService<IRepository<TransportFuelType, Guid>>().InsertAsync(fuel, autoSave: true);
		var vehicle = new TransportVehicle(Guid.NewGuid(), TestTenantId, source.AcademicMediumId, "GJ01FIXTURE", "1", null,
			type.Id, "Fixture", "Bus", "2025", 20, "White", null, "School", fuel.Id, false, null);
		vehicle.SetAcademicYear(yearId);
		await GetRequiredService<IRepository<TransportVehicle, Guid>>().InsertAsync(vehicle, autoSave: true);
		var definition = new TransportSeatLayoutDefinition(5, 2, 2, "RowLetter", "Right", "Left", null, []);
		var layout = new TransportSeatLayout(Guid.NewGuid(), TestTenantId, yearId, type.Id, "Fixture layout", definition, true);
		await GetRequiredService<IRepository<TransportSeatLayout, Guid>>().InsertAsync(layout, autoSave: true);
		var version = new TransportVehicleSeatLayout(Guid.NewGuid(), TestTenantId, yearId, vehicle.Id, layout.Id, type.Id, layout.Name, 1, definition);
		await GetRequiredService<IRepository<TransportVehicleSeatLayout, Guid>>().InsertAsync(version, autoSave: true);
		var trip = new TransportScheduledTrip(Guid.NewGuid(), TestTenantId, source.AcademicMediumId, route.Id, "Pickup", "Pickup", [1, 2, 3, 4, 5, 6],
			new TimeOnly(7, 0), new TimeOnly(8, 0), 20, vehicle.Id, null, null, false);
		trip.SetAcademicYear(yearId);
		trip.Publish(source.EffectiveFrom);
		await GetRequiredService<IRepository<TransportScheduledTrip, Guid>>().InsertAsync(trip, autoSave: true);
		await GetRequiredService<IRepository<TransportScheduledTripStop, Guid>>().InsertAsync(new(Guid.NewGuid(), TestTenantId, trip.Id, stop.Id, 1,
			new TimeOnly(7, 15), null), autoSave: true);
		var seat = new TransportSeatAllocation(Guid.NewGuid(), TestTenantId, yearId, source.Id, trip.Id, vehicle.Id, version.Id, "Pickup", 1, 1, source.EffectiveFrom, null);
		await GetRequiredService<IRepository<TransportSeatAllocation, Guid>>().InsertAsync(seat, autoSave: true);
		return seat.Id;
	}
}
