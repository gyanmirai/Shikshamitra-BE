using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalarySlips;
using ShikshaMitra.HR.Payroll.Services;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Settings;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public sealed class PayslipCorrectionEvidenceFactAttribute : FactAttribute
{
	public PayslipCorrectionEvidenceFactAttribute()
	{
		if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PAYROLL_PAYSLIP_CORRECTION_EVIDENCE_TEST_POSTGRES")))
			Skip = "Set PAYROLL_PAYSLIP_CORRECTION_EVIDENCE_TEST_POSTGRES to a fresh owned loopback payroll_tests_* database and run each PostgreSQL test separately.";
	}
}

public sealed class PayslipCorrectionEvidenceTestFactory : PayslipPostgresTestFactory
{
	protected override string ConnectionVariable => "PAYROLL_PAYSLIP_CORRECTION_EVIDENCE_TEST_POSTGRES";
}

[Collection(ApiTestCollection.Name)]
public class PayslipCorrectionEvidenceApi_Tests
{
	[Fact]
	public void Protected_dates_require_explicit_keep_and_equal_replacement_keeps_the_root_boundary()
	{
		var date = new DateOnly(2026, 10, 1);
		var workStart = new TimeOnly(9, 0);
		var arrival = new AttendancePunchEvidence(
			new DateTimeOffset(date.ToDateTime(workStart), TimeSpan.Zero), workStart,
			new DateTimeOffset(2026, 10, 1, 3, 30, 0, TimeSpan.Zero));
		var arrivalRole = FrozenLateRole.Create(workStart, workStart);
		var emptyRole = FrozenLateRole.Create(null, null);
		var attendance = new FrozenPayrollDay(date, FrozenAttendanceMode.CanonicalOrdinary, true,
			EmployeeAttendanceStatusType.Present, arrival, default, "Asia/Kolkata", false, false, true, 1m,
			null, null, null, null, null, null, null, workStart, new TimeOnly(17, 0), null, arrivalRole, arrivalRole, arrivalRole);
		var approvedOnly = attendance with
		{
			Date = date.AddDays(1), Mode = FrozenAttendanceMode.ApprovedHalfNoAttendance, RecordPresent = false,
			Status = null, In = default, MonthlyLateDeduction = emptyRole, PriorDayLateHistory = emptyRole,
			CurrentDayLate = emptyRole, ApprovedLeaveId = Guid.NewGuid(), LeaveUnits = new PayrollLeaveUnits(0.5m, 0m),
			WorkStart = workStart, WorkEnd = new TimeOnly(13, 0), LeaveStart = new TimeOnly(13, 0), LeaveEnd = new TimeOnly(17, 0)
		};
		var policy = new FrozenAttendancePolicy(Guid.NewGuid(), 1, default, 100, 50, default, 5, 0, default, 1, null, false, null, null);
		attendance = attendance with { DailyPolicy = policy };
		var basis = new FrozenPayrollAttendanceBasis(2, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "2026-10",
			Guid.NewGuid(), Guid.NewGuid(), 31m, default, false, policy with { Grace = 15 }, [attendance, approvedOnly]);
		var original = FrozenPayslipAttendanceReplay.Initial(basis);
		var edit = new PayslipCorrectionAttendanceEditDto
		{
			Date = date, RecordPresent = true, Status = EmployeeAttendanceStatusType.Present,
			InPunchEdit = new() { Operation = "replace", Value = "09:00" }, OutPunchEdit = new() { Operation = "keep" }
		};
		var keep = new PayslipCorrectionAttendanceEditDto
		{
			Date = approvedOnly.Date, RecordPresent = false, Status = null,
			InPunchEdit = new() { Operation = "keep" }, OutPunchEdit = new() { Operation = "keep" }
		};

		Should.Throw<BusinessException>(() => FrozenPayslipAttendanceReplay.Edit(basis, original, [edit]))
			.Code.ShouldBe(HRErrorCodes.AttendancePunchEditInvalid);
		FrozenPayslipAttendanceReplay.Edit(basis, original, [edit, keep]).ShouldBeSameAs(original);
		edit.InPunchEdit = new() { Operation = "replace", Value = "08:59" };
		var early = FrozenPayslipAttendanceReplay.Edit(basis, original, [edit, keep]);
		early.Results[0].CurrentDayLate.ShouldBeFalse();
		early.Results[0].MonthlyLate.ShouldBeFalse();
		edit.InPunchEdit = new() { Operation = "replace", Value = "09:06" };
		var late = FrozenPayslipAttendanceReplay.Edit(basis, original, [edit, keep]);
		late.Results[0].CurrentDayLate.ShouldBeTrue();
		late.Results[0].MonthlyLate.ShouldBeFalse();
		// The same late arrival on the person's holiday stays exempt, as it was when the payslip was issued.
		var holiday = basis with { Days = [attendance with { HolidayWork = true, CurrentDayLate = emptyRole,
			PriorDayLateHistory = emptyRole, MonthlyLateDeduction = emptyRole }, approvedOnly] };
		FrozenPayslipAttendanceReplay.Edit(holiday, FrozenPayslipAttendanceReplay.Initial(holiday), [edit, keep])
			.Results[0].CurrentDayLate.ShouldBeFalse();
		JsonSerializer.Serialize(attendance).ShouldNotContain(nameof(FrozenPayrollDay.HolidayWork));
		JsonSerializer.Deserialize<FrozenPayrollDay>(JsonSerializer.Serialize(holiday.Days[0])).ShouldBe(holiday.Days[0]);
		keep.InPunchEdit = new() { Operation = "clear" };
		Should.Throw<BusinessException>(() => FrozenPayslipAttendanceReplay.Edit(basis, original, [edit, keep]))
			.Code.ShouldBe(HRErrorCodes.AttendancePunchEditInvalid);
	}

	[PayslipCorrectionEvidenceFact]
	public async Task Issued_correction_restores_frozen_school_clock_after_the_tenant_zone_changes()
	{
		using var factory = new PayslipCorrectionEvidenceTestFactory();
		var workflow = new EsiPayrollWorkflowScenario(factory);
		var api = workflow.Api;
		var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		await PayrollTestHelper.SetSchoolProfileForTestAsync(factory, "Synthetic Replay School", "Synthetic Road, Ahmedabad");
		await workflow.ConfigureAsync(true);
		var now = DateTime.UtcNow;
		var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-1);
		var day = Enumerable.Range(0, 7).Select(offset => month.AddDays(offset)).First(date => date.DayOfWeek == DayOfWeek.Monday);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(api, "SyntheticFrozenClock", dateOfJoining: month);
		await workflow.EnrollAsync(employee.Id, "1234567890");
		await workflow.SaveCompensationAsync(employee.Id, month, "GROSS", 19999m);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.ActivateAsync(employee.Id));
		await EmployeeTestHelper.SetWorkShiftForTestAsync(factory, employee.Id, factory.SeededShiftId, DateOnly.FromDateTime(month));
		await workflow.SeedAttendanceAsync(employee.Id, month);
		await SetZoneAsync("Asia/Kolkata");
		await EsiPayrollWorkflowScenario.RequireSuccess(await api.PostAsJsonAsync("/api/hr/attendance/take-attendance/day/save", new
		{
			attendanceDate = day.ToString("yyyy-MM-dd"),
			entries = new[] { new { employeeId = employee.Id, statusWire = "PRESENT",
				inPunchEdit = new { operation = "replace", value = "09:07:30.123456" },
				outPunchEdit = new { operation = "replace", value = "17:00:00" } } }
		}, json));
		var preview = await workflow.CalculateAsync(month);
		await workflow.ReviewAsync(preview.Id, employee.Id, month);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.LockAsync(preview.Id, employee.Id, month));
		var issued = (await api.GetFromJsonAsync<List<PayslipDocumentDto>>(
			$"/api/payroll/payslip-documents?employeeId={employee.Id}&monthYear={month:yyyy-MM}", json))!.Single();

		await InTenantAsync(async services =>
		{
			var document = await services.GetRequiredService<IRepository<PayslipDocument, Guid>>().GetAsync(issued.Id);
			var evidence = JsonNode.Parse(document.CorrectionBasisJson!)!.AsObject();
			var descendantId = Guid.NewGuid();
			evidence["rootSourceDocumentId"] = descendantId;
			var selfRootedDescendant = new PayslipDocument(descendantId, document.TenantId, document.SalarySlipId,
				document.EmployeeId, document.MonthYear, 2, document.IssuedAt, document.IssuedBy, document.FactsJson,
				[1], document.Id, "Synthetic replacement", Guid.NewGuid(), document.CorrectionBasisVersion, evidence.ToJsonString());
			Should.Throw<BusinessException>(() => PayslipIssuanceService.ValidateDocumentBasis(selfRootedDescendant))
				.Code.ShouldBe(HRErrorCodes.PayslipDocumentInvalid);
			evidence["rootSourceDocumentId"] = document.Id;

			var monthly = evidence["MonthlyPolicy"]!.AsObject();
			var grace = monthly["Grace"]!.DeepClone();
			monthly.Remove("Grace").ShouldBeTrue();
			Should.Throw<BusinessException>(() =>
				FrozenPayrollAttendanceBasis.Read(document.CorrectionBasisVersion, evidence.ToJsonString()))
				.Code.ShouldBe(HRErrorCodes.PayrollPreviewStale);
			monthly["Grace"] = grace;
			var dayEvidence = evidence["Days"]!.AsArray()[day.Day - 1]!.AsObject();
			dayEvidence["In"]!.AsObject().Remove("LegacyValue").ShouldBeTrue();
			Should.Throw<BusinessException>(() =>
				FrozenPayrollAttendanceBasis.Read(document.CorrectionBasisVersion, evidence.ToJsonString()))
				.Code.ShouldBe(HRErrorCodes.PayrollPreviewStale);
		});

		await SetZoneAsync("Asia/Dubai");
		var command = new StartPayslipCorrectionDto
		{
			DocumentId = issued.Id, IdempotencyKey = Guid.NewGuid(), Reason = "Restore synthetic original punch"
		};
		var open = await api.PostAsJsonAsync("/api/payroll/payslip-corrections", command, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(open);
		var opened = await open.Content.ReadAsStringAsync();
		var draft = JsonSerializer.Deserialize<PayslipCorrectionDto>(opened, json)!;
		draft.AttendanceEvidenceVersion.ShouldBe(2);
		var original = draft.Attendance.Single(row => row.Date == DateOnly.FromDateTime(day));
		original.SchoolLocalTimeIn.ShouldBe("09:07:30.123456");
		original.CanRestoreOriginalPunches.ShouldBeTrue();
		var omitted = await api.PostAsJsonAsync($"/api/payroll/payslip-corrections/{draft.Id}/calculate", new
		{
			concurrencyStamp = draft.ConcurrencyStamp, attendanceEdits = Array.Empty<object>()
		}, json);
		omitted.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var corrected = await EditAsync(draft, "replace", "09:02:11");
		corrected.Attendance.Single(row => row.Date == original.Date).SchoolLocalTimeIn.ShouldBe("09:02:11");
		var restored = await EditAsync(corrected, "restoreOriginal", null);
		var restoredDay = restored.Attendance.Single(row => row.Date == original.Date);
		restoredDay.SchoolLocalTimeIn.ShouldBe(original.SchoolLocalTimeIn);
		restoredDay.TimeIn.ShouldBe(original.TimeIn);
		restoredDay.TimeOut.ShouldBe(original.TimeOut);

		var changed = await api.PostAsJsonAsync("/api/payroll/payslip-corrections", new StartPayslipCorrectionDto
		{
			DocumentId = command.DocumentId, IdempotencyKey = command.IdempotencyKey, Reason = "Changed retry reason"
		}, json);
		changed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await changed.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayslipConflict);

		var retry = await api.PostAsJsonAsync("/api/payroll/payslip-corrections", command, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(retry);
		(await retry.Content.ReadAsStringAsync()).ShouldBe(opened);
		var review = await api.PostAsJsonAsync($"/api/payroll/payslip-corrections/{draft.Id}/review",
			new PayslipCorrectionActionDto { ConcurrencyStamp = restored.ConcurrencyStamp }, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(review);
		var reviewed = (await review.Content.ReadFromJsonAsync<PayslipCorrectionDto>(json))!;
		var apply = new PayslipCorrectionActionDto { ConcurrencyStamp = reviewed.ConcurrencyStamp };
		var result = await api.PostAsJsonAsync($"/api/payroll/payslip-corrections/{draft.Id}/apply", apply, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(result);
		var applied = await api.PostAsJsonAsync($"/api/payroll/payslip-corrections/{draft.Id}/apply", apply, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(applied);
		(await applied.Content.ReadAsStringAsync()).ShouldBe(await result.Content.ReadAsStringAsync());

		var appliedCorrection = (await result.Content.ReadFromJsonAsync<PayslipCorrectionDto>(json))!;
		using (var documentCommands = new SelectCommandCapture("HR_PayslipDocuments"))
		{
			var history = (await api.GetFromJsonAsync<List<PayslipCorrectionDto>>(
				$"/api/payroll/payslip-corrections?documentId={appliedCorrection.ResultDocumentId!.Value}", json))!;
			var saved = history.Single(x => x.Id == appliedCorrection.Id);
			saved.Status.ShouldBe(appliedCorrection.Status);
			saved.ConcurrencyStamp.ShouldBe(appliedCorrection.ConcurrencyStamp);
			documentCommands.Commands.Count.ShouldBe(2);
			documentCommands.Commands.ShouldNotContain(sql => sql.Contains("\"Pdf\"", StringComparison.OrdinalIgnoreCase)
				|| sql.Contains("\"FactsJson\"", StringComparison.OrdinalIgnoreCase));
		}
		var replaceCommand = new ReplacePayslipFactsDto
		{
			DocumentId = appliedCorrection.ResultDocumentId!.Value,
			IdempotencyKey = Guid.NewGuid(),
			Reason = "Refresh synthetic employee facts"
		};
		const string replaceUrl = "/api/payroll/payslip-documents/replace-facts";
		var replacement = await api.PostAsJsonAsync(replaceUrl, replaceCommand, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(replacement);
		var replacementRetry = await api.PostAsJsonAsync(replaceUrl, replaceCommand, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(replacementRetry);
		(await replacementRetry.Content.ReadAsStringAsync()).ShouldBe(await replacement.Content.ReadAsStringAsync());

		var basisJson = await ReplaceBasisAsync(issued.Id, "{}");
		try
		{
			var malformedStart = await api.PostAsJsonAsync("/api/payroll/payslip-corrections", command, json);
			malformedStart.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			(await malformedStart.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayslipConflict);
			var malformedReplacement = await api.PostAsJsonAsync(replaceUrl, replaceCommand, json);
			malformedReplacement.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			(await malformedReplacement.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayslipConflict);
		}
		finally { await ReplaceBasisAsync(issued.Id, basisJson); }

		var replacementDocument = (await replacement.Content.ReadFromJsonAsync<PayslipDocumentDto>(json))!;
		await EsiPayrollWorkflowScenario.RequireSuccess(await api.PostAsJsonAsync("/api/payroll/payslip-corrections",
			new StartPayslipCorrectionDto
			{
				DocumentId = replacementDocument.Id, IdempotencyKey = Guid.NewGuid(), Reason = "Later pending synthetic correction"
			}, json));

		await InTenantAsync(async services =>
		{
			var receipts = services.GetRequiredService<IRepository<PayrollCommandReceipt, Guid>>();
			await receipts.DeleteAsync(row => row.Key == command.IdempotencyKey || row.Key == replaceCommand.IdempotencyKey);
		});
		var lostStart = await api.PostAsJsonAsync("/api/payroll/payslip-corrections", command, json);
		lostStart.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await lostStart.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayslipConflict);
		var lostReplacement = await api.PostAsJsonAsync(replaceUrl, replaceCommand, json);
		lostReplacement.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await lostReplacement.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayslipConflict);

		var originalStartBasis = await ReplaceBasisAsync(issued.Id, "{}");
		var originalReplacementBasis = await ReplaceBasisAsync(replaceCommand.DocumentId, "{}");
		try
		{
			var corruptLostStart = await api.PostAsJsonAsync("/api/payroll/payslip-corrections", command, json);
			corruptLostStart.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			(await corruptLostStart.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayslipConflict);
			var corruptLostReplacement = await api.PostAsJsonAsync(replaceUrl, replaceCommand, json);
			corruptLostReplacement.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
			(await corruptLostReplacement.Content.ReadAsStringAsync()).ShouldContain(HRErrorCodes.PayslipConflict);
		}
		finally
		{
			await ReplaceBasisAsync(replaceCommand.DocumentId, originalReplacementBasis);
			await ReplaceBasisAsync(issued.Id, originalStartBasis);
		}

		async Task<string> ReplaceBasisAsync(Guid documentId, string value)
		{
			string? saved = null;
			await InTenantAsync(async services =>
			{
				var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				var document = await services.GetRequiredService<IRepository<PayslipDocument, Guid>>().GetAsync(documentId);
				var property = db.Entry(document).Property(row => row.CorrectionBasisJson);
				saved = property.CurrentValue;
				property.CurrentValue = value;
			});
			return saved!;
		}

		async Task<PayslipCorrectionDto> EditAsync(PayslipCorrectionDto current, string op, string? clock)
		{
			var input = clock is null ? (object)new { operation = op } : new { operation = op, value = clock };
			var response = await api.PostAsJsonAsync($"/api/payroll/payslip-corrections/{current.Id}/calculate", new
			{
				concurrencyStamp = current.ConcurrencyStamp,
				attendanceEdits = new[] { new { date = original.Date, recordPresent = true, status = original.Status,
					inPunchEdit = input, outPunchEdit = new { operation = "keep" } } }
			}, json);
			await EsiPayrollWorkflowScenario.RequireSuccess(response);
			return (await response.Content.ReadFromJsonAsync<PayslipCorrectionDto>(json))!;
		}

		Task SetZoneAsync(string zone) => InTenantAsync(async services =>
		{
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			var settings = services.GetRequiredService<ISettingManager>();
			await settings.SetForTenantAsync(tenantId, ShikshaMitraSettingDefinitionProvider.HrReportingTimeZone, zone, forceToSet: true);
		});

		async Task InTenantAsync(Func<IServiceProvider, Task> operation)
		{
			using var scope = factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			await operation(services);
			await unit.CompleteAsync();
		}
	}

	[PayslipCorrectionEvidenceFact]
	public async Task Reissued_coverage_evidence_invalidates_later_payroll_and_preserves_other_contribution_periods()
	{
		using var factory = new PayslipCorrectionEvidenceTestFactory();
		var workflow = new EsiPayrollWorkflowScenario(factory);
		var api = workflow.Api;
		var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
		await PayrollTestHelper.EnsureActiveEsiTestSetupAsync(factory);
		await workflow.ConfigureAsync(true);
		var now = DateTime.UtcNow;
		var sourceMonth = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
		var laterMonth = sourceMonth.AddMonths(1);
		var (_, periodEnd) = EsiStatutoryCalculator.GetContributionPeriod(sourceMonth);
		var continuityApplies = laterMonth <= periodEnd;
		var outsideMonth = periodEnd.AddDays(1);
		if (outsideMonth == laterMonth) outsideMonth = outsideMonth.AddMonths(1);
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(api, "PayslipCoverageEvidence", dateOfJoining: sourceMonth);
		await workflow.EnrollAsync(employee.Id, "1234567890");
		await workflow.SaveCompensationAsync(employee.Id, sourceMonth, "GROSS", 22000m);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.ActivateAsync(employee.Id));
		await workflow.SeedAttendanceAsync(employee.Id, sourceMonth);
		await workflow.SeedAttendanceAsync(employee.Id, laterMonth);
		await workflow.SeedAttendanceAsync(employee.Id, outsideMonth);
		var sourceRun = await workflow.CalculateAsync(sourceMonth);
		var sourceItem = await workflow.EmployeeAsync(sourceRun.Id, employee.Id);
		sourceItem.EmployeeStateInsuranceCoverageDecision.ShouldBe("ABOVE_WAGE_CEILING");
		EmployeeEsi(sourceItem).ShouldBe(0);
		sourceItem.DeductionComponents.Single(x => x.Name == "Professional Tax").Amount.ShouldBe(200);
		sourceItem.NetPay.ShouldBe(21800);
		sourceItem.EmployerCost.ShouldBe(22000);
		await workflow.ReviewAsync(sourceRun.Id, employee.Id, sourceMonth);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.LockAsync(sourceRun.Id, employee.Id, sourceMonth));
		var documentsUrl = $"/api/payroll/payslip-documents?employeeId={employee.Id}&monthYear={sourceMonth:yyyy-MM}";
		var original = (await api.GetFromJsonAsync<List<PayslipDocumentDto>>(documentsUrl, json))!.Single();

		await EsiPayrollWorkflowScenario.RequireSuccess(await api.PostAsJsonAsync(
			$"/api/payroll/statutory-schemes/esi/employees/{employee.Id}/overrides", new CreateStatutoryOverrideDto
			{
				OverrideType = "ForceCovered",
				EffectiveFrom = sourceMonth,
				EffectiveTo = sourceMonth.AddMonths(1).AddDays(-1),
				Reason = "Synthetic correction of omitted contribution-period coverage evidence",
				EvidenceReference = "SYNTHETIC_APPROVED_COVERAGE_EVIDENCE"
			}, json));
		var response = await api.PostAsJsonAsync("/api/payroll/payslip-corrections", new StartPayslipCorrectionDto
		{
			DocumentId = original.Id,
			IdempotencyKey = Guid.NewGuid(),
			Reason = "Correct the synthetic source-period coverage evidence"
		}, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		var draft = (await response.Content.ReadFromJsonAsync<PayslipCorrectionDto>(json))!;
		response = await api.PostAsJsonAsync($"/api/payroll/payslip-corrections/{draft.Id}/calculate",
			new CalculatePayslipCorrectionDto { ConcurrencyStamp = draft.ConcurrencyStamp, Attendance = draft.Attendance }, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		var calculated = (await response.Content.ReadFromJsonAsync<PayslipCorrectionDto>(json))!;
		calculated.Candidate!.EmployeeStateInsuranceCoverageDecision.ShouldBe("FORCE_COVERED_OVERRIDE");
		EmployeeEsi(calculated.Candidate).ShouldBe(165);
		calculated.Candidate.EmployerContributions.Sum(x => Convert.ToDouble(x.Amount)).ShouldBe(715);
		calculated.Candidate.DeductionComponents.Single(x => x.Name == "Professional Tax").Amount.ShouldBe(200);
		calculated.Candidate.TotalDeduction.ShouldBe(365);
		calculated.Candidate.NetPay.ShouldBe(21635);
		calculated.Candidate.EmployerCost.ShouldBe(22715);
		response = await api.PostAsJsonAsync($"/api/payroll/payslip-corrections/{draft.Id}/review",
			new PayslipCorrectionActionDto { ConcurrencyStamp = calculated.ConcurrencyStamp }, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		var reviewed = (await response.Content.ReadFromJsonAsync<PayslipCorrectionDto>(json))!;

		var later = await workflow.CalculateAsync(laterMonth);
		(await workflow.EmployeeAsync(later.Id, employee.Id)).EmployeeStateInsuranceCoverageDecision.ShouldBe("ABOVE_WAGE_CEILING");
		EmployeeEsi(await workflow.EmployeeAsync(later.Id, employee.Id)).ShouldBe(0);
		await workflow.ReviewAsync(later.Id, employee.Id, laterMonth);
		var outside = await workflow.CalculateAsync(outsideMonth);
		EmployeeEsi(await workflow.EmployeeAsync(outside.Id, employee.Id)).ShouldBe(0);
		await workflow.ReviewAsync(outside.Id, employee.Id, outsideMonth);

		var apply = new PayslipCorrectionActionDto { ConcurrencyStamp = reviewed.ConcurrencyStamp };
		response = await api.PostAsJsonAsync($"/api/payroll/payslip-corrections/{draft.Id}/apply", apply, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		var applied = (await response.Content.ReadFromJsonAsync<PayslipCorrectionDto>(json))!;
		applied.Status.ShouldBe("APPLIED");
		var laterStatus = await workflow.StatusAsync(later.Id);
		laterStatus.Status.ShouldBe(continuityApplies ? "SUPERSEDED" : "SUCCEEDED");
		laterStatus.IsCurrent.ShouldBe(!continuityApplies);
		if (continuityApplies)
		{
			var staleReview = await api.PostAsJsonAsync("/api/payroll/run/reviews",
				new { month = laterMonth.ToString("yyyy-MM"), previewRunId = later.Id, employeeIds = new[] { employee.Id } });
			var staleReviewBody = await staleReview.Content.ReadAsStringAsync();
			staleReview.StatusCode.ShouldBe(HttpStatusCode.Conflict, staleReviewBody);
			staleReviewBody.ShouldContain(HRErrorCodes.PayrollPreviewStale);
			var staleLock = await workflow.LockAsync(later.Id, employee.Id, laterMonth);
			var staleLockBody = await staleLock.Content.ReadAsStringAsync();
			staleLock.StatusCode.ShouldBe(HttpStatusCode.Conflict, staleLockBody);
			staleLockBody.ShouldContain(HRErrorCodes.PayrollPreviewStale);
		}
		var outsideStatus = await workflow.StatusAsync(outside.Id);
		outsideStatus.Status.ShouldBe("SUCCEEDED");
		outsideStatus.IsCurrent.ShouldBeTrue();
		var freshLater = await workflow.CalculateAsync(laterMonth);
		var fresh = await workflow.EmployeeAsync(freshLater.Id, employee.Id);
		fresh.EmployeeStateInsuranceCoverageDecision.ShouldBe(continuityApplies ? "CONTRIBUTION_PERIOD_CONTINUATION" : "ABOVE_WAGE_CEILING");
		EmployeeEsi(fresh).ShouldBe(continuityApplies ? 165 : 0);
		fresh.DeductionComponents.Single(x => x.Name == "Professional Tax").Amount.ShouldBe(200);
		fresh.NetPay.ShouldBe(continuityApplies ? 21635 : 21800);
		fresh.EmployerCost.ShouldBe(continuityApplies ? 22715 : 22000);
		await workflow.ReviewAsync(freshLater.Id, employee.Id, laterMonth);
		await EsiPayrollWorkflowScenario.RequireSuccess(await workflow.LockAsync(freshLater.Id, employee.Id, laterMonth));
		var laterSlip = (await api.GetFromJsonAsync<SalarySlipResponse>(
			$"/api/payroll/salary-slips?employeeId={employee.Id}&monthYear={laterMonth:yyyy-MM}", json))!;
		laterSlip.Status.ShouldBe("Finalized");
		laterSlip.NetSalary.ShouldBe(fresh.NetPay);
		response = await api.PostAsJsonAsync($"/api/payroll/payslip-corrections/{draft.Id}/apply", apply, json);
		await EsiPayrollWorkflowScenario.RequireSuccess(response);
		(await response.Content.ReadFromJsonAsync<PayslipCorrectionDto>(json))!.ResultDocumentId.ShouldBe(applied.ResultDocumentId);
		var versions = (await api.GetFromJsonAsync<List<PayslipDocumentDto>>(documentsUrl, json))!;
		versions.Count.ShouldBe(2);
		versions.Single(x => x.IsCurrent).Id.ShouldBe(applied.ResultDocumentId!.Value);
		Convert.ToHexString(SHA256.HashData(await api.GetByteArrayAsync($"/api/payroll/payslip-documents/{original.Id}/pdf"))).ShouldBe(original.Sha256);
		factory.Messages.ShouldBeEmpty();
	}

	private static double EmployeeEsi(RunPayrollItem item) => item.DeductionComponents
		.Where(x => x.Name == "Employee State Insurance (ESI) - Auto").Sum(x => Convert.ToDouble(x.Amount));
}
