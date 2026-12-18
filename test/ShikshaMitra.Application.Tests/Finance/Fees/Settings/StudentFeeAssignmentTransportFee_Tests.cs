using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Fees.StudentFeeAssignment;
using ShikshaMitra.Students;
using ShikshaMitra.Transport;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Settings;

public partial class FeeStructureAppService_CollectionPolicy_Tests
{
	[Fact]
	public async Task Approved_Transport_Adds_One_Dated_Prorated_Fee_And_Replay_Preserves_Existing_Dues()
	{
		using var reviewer = Reviewer();
		using var tenant = _currentTenant.Change(TestTenantId);
		var (input, feeHeadId) = await VariableAssignmentAsync(variable: true, optional: true, addAdditionalHead: true,
			monthlyTerm: true, admissionCutoffAction: "HalfCharge", transportHead: true);
		var finance = GetRequiredService<IStudentFeeStructureAppService>();
		input.PreviewToken = (await finance.PreviewAsync(input)).PreviewToken;
		await finance.AssignAsync(input);
		var dues = GetRequiredService<IRepository<DueFee, Guid>>();
		var tuition = (await dues.GetListAsync(row => row.StudentId == input.StudentId && row.FeeHeadId != feeHeadId)).First();
		tuition.ApplyPayment(1m);
		await dues.UpdateAsync(tuition, autoSave: true);

		var approved = await RecordTransportFeeRequestAsync(input.StudentId, input.AcademicYearId, new(2026, 1, 16), 250m);
		var job = GetRequiredService<TransportStudentFeeSyncJob>();
		await job.ExecuteAsync(approved);
		await job.ExecuteAsync(approved);

		var status = await GetRequiredService<TransportStudentFeeSyncStatusReader>().GetAsync([approved.AssignmentId]);
		status[approved.AssignmentId].State.ShouldBe("Applied", status[approved.AssignmentId].Reason);
		var structure = (await finance.GetByStudentIdAsync(input.StudentId, input.AcademicYearId)).Assignment!;
		var period = structure.Heads.Single(head => head.FeeHeadId == feeHeadId).OptionalServicePeriods!.ShouldHaveSingleItem();
		period.StartDate.ShouldBe(approved.EffectiveStartDate);
		period.RatePerPeriod.ShouldBe(250m);
		period.FeePeriod.ShouldBe("Monthly");
		var transportDues = (await dues.GetListAsync(row => row.StudentId == input.StudentId && row.FeeHeadId == feeHeadId))
			.OrderBy(row => row.CoverageStartDate).ToArray();
		transportDues.Select(row => row.OriginalAmount).ShouldBe([125m, 250m, 250m]);
		transportDues.ShouldAllBe(row => row.GetOptionalServicePeriodId() == approved.AssignmentId);
		(await dues.GetAsync(tuition.Id)).PaidAmount.ShouldBe(1m);
		var history = await finance.GetHistoryAsync(input.StudentId, new() { AcademicYearId = input.AcademicYearId });
		history.Items.Where(item => item.Action == "Approved transport fee synchronized").ShouldHaveSingleItem();
	}

	[Fact]
	public async Task Transport_Fee_Waits_For_An_Existing_Student_Fee_Structure()
	{
		using var reviewer = Reviewer();
		using var tenant = _currentTenant.Change(TestTenantId);
		var (input, _) = await VariableAssignmentAsync(variable: true, optional: true, addAdditionalHead: true, transportHead: true);
		var approved = await RecordTransportFeeRequestAsync(input.StudentId, input.AcademicYearId, new(2026, 1, 16), 250m);
		var job = GetRequiredService<TransportStudentFeeSyncJob>();
		await job.ExecuteAsync(approved);
		var status = await GetRequiredService<TransportStudentFeeSyncStatusReader>().GetAsync([approved.AssignmentId]);
		status[approved.AssignmentId].State.ShouldBe("ActionRequired");
		status[approved.AssignmentId].Reason.ShouldBe("Assign the student's Finance Fee Structure before retrying.");
		(await GetRequiredService<IRepository<DueFee, Guid>>().GetListAsync(row => row.StudentId == input.StudentId)).ShouldBeEmpty();
	}

	[Fact]
	public async Task Transport_Fee_Waits_For_Earlier_Approved_Service_When_Changes_Run_Out_Of_Order()
	{
		using var reviewer = Reviewer();
		using var tenant = _currentTenant.Change(TestTenantId);
		var (input, feeHeadId) = await VariableAssignmentAsync(variable: true, optional: true, addAdditionalHead: true,
			monthlyTerm: true, admissionCutoffAction: "HalfCharge", transportHead: true);
		var finance = GetRequiredService<IStudentFeeStructureAppService>();
		input.PreviewToken = (await finance.PreviewAsync(input)).PreviewToken;
		await finance.AssignAsync(input);
		var earlier = await RecordTransportFeeRequestAsync(input.StudentId, input.AcademicYearId, new(2025, 11, 1), 200m);
		var later = await RecordTransportFeeRequestAsync(input.StudentId, input.AcademicYearId, new(2026, 1, 1), 300m, earlier.AssignmentId);
		var transport = GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>();
		var earlierRow = await transport.GetAsync(earlier.AssignmentId);
		earlierRow.Close(later.EffectiveStartDate.ToDateTime(TimeOnly.MinValue), null);
		await transport.UpdateAsync(earlierRow, autoSave: true);

		var job = GetRequiredService<TransportStudentFeeSyncJob>();
		await Should.ThrowAsync<InvalidOperationException>(() => job.ExecuteAsync(later));
		await job.ExecuteAsync(earlier);
		await job.ExecuteAsync(later);

		var dues = await GetRequiredService<IRepository<DueFee, Guid>>().GetListAsync(row =>
			row.StudentId == input.StudentId && row.FeeHeadId == feeHeadId);
		dues.OrderBy(row => row.CoverageStartDate).Select(row => row.OriginalAmount).ShouldBe([200m, 200m, 300m, 300m, 300m]);
		var structure = (await finance.GetByStudentIdAsync(input.StudentId, input.AcademicYearId)).Assignment!;
		var periods = structure.Heads.Single(head => head.FeeHeadId == feeHeadId).OptionalServicePeriods!;
		periods.Select(period => period.StartDate).ShouldBe([earlier.EffectiveStartDate, later.EffectiveStartDate]);
		periods[0].EndDate.ShouldBe(later.EffectiveStartDate.AddDays(-1));
	}

	private async Task<TransportStudentFeeRequestedV1> RecordTransportFeeRequestAsync(Guid studentId, Guid yearId, DateOnly effective,
		decimal amount, Guid? priorAssignmentId = null)
	{
		var student = await GetRequiredService<IRepository<Student, Guid>>().GetAsync(studentId);
		var memberId = priorAssignmentId is Guid prior
			? (await GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>().GetAsync(prior)).MemberId : Guid.NewGuid();
		var applicationId = Guid.NewGuid();
		var assignmentId = Guid.NewGuid();
		var routeId = Guid.NewGuid();
		var stopId = Guid.NewGuid();
		var application = new TransportApplication(applicationId, TestTenantId, student.AcademicMediumId,
			priorAssignmentId.HasValue ? TransportApplicationType.StopChange : TransportApplicationType.NewEnrollment,
			TransportMemberType.Student, memberId, studentId, null, stopId,
			null, null, null, null, null, "Test Transport Student", null, null, null, null, null, null);
		application.SetAcademicYear(yearId);
		application.RecordApproval(routeId, stopId, stopId, amount, effective, assignmentId, null, null);
		var transport = new TransportMemberRouteAssignment(assignmentId, TestTenantId, student.AcademicMediumId, memberId,
			routeId, stopId, applicationId, effective.ToDateTime(TimeOnly.MinValue), amount, null);
		transport.SetAcademicYear(yearId);
		transport.RecordServiceStops(stopId, stopId, priorAssignmentId);
		transport.RecordPricingVersion(Guid.NewGuid(), "Monthly", null);
		await GetRequiredService<IRepository<TransportApplication, Guid>>().InsertAsync(application, autoSave: true);
		await GetRequiredService<IRepository<TransportMemberRouteAssignment, Guid>>().InsertAsync(transport, autoSave: true);
		return new(TestTenantId, yearId, studentId, applicationId, assignmentId, effective, priorAssignmentId, amount, "Monthly");
	}
}
