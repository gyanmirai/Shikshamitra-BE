using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves.AttendanceRegister;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[RemoteService(false)]
[Authorize(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.View)]
public class AttendanceRegisterAppService(
	AttendanceRegisterReader registerReader,
	AttendanceRegisterModelChoice modelChoice)
	: ApplicationService, IAttendanceRegisterAppService
{
	private AttendanceRegisterAdjustmentWorkflow Adjustments =>
		LazyServiceProvider.LazyGetRequiredService<AttendanceRegisterAdjustmentWorkflow>();

	public Task<AttendanceRegisterResponse> GetAsync(GetAttendanceRegisterInput input) =>
		registerReader.GetAsync(input);

	public async Task<GroupedAttendanceRegisterResponse> GetGroupedAsync(GetGroupedAttendanceRegisterInput input)
	{
		RegisterReadDiagnostics.Mark(RegisterPhase.Entry);
		// A single employee expansion can reuse the model selected by the roster.
		// A direct detail request must not select a model for later summaries.
		var useSummary = CurrentUnitOfWork?.Options.IsTransactional != true &&
			(input.IncludeDays ? input.EmployeeId.HasValue && modelChoice.SummarySelected : modelChoice.UseSummary());
		if (!useSummary)
			return await registerReader.GetGroupedAsync(input);

		// Keep this model local to the materialized response, including all its joins.
		using var read = AttendanceSummaryRead.Begin(UnitOfWorkManager);
		var page = await registerReader.GetGroupedAsync(input);
		await read.CompleteAsync();
		return page;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.Add)]
	public Task<AttendanceRegisterAdjustmentResult> AdjustAsync(AttendanceRegisterAdjustRequest input) =>
		Adjustments.AdjustAsync(input);

	[Authorize(ShikshaMitraSubmodulePermissions.HR.AttendanceAndLeave_AttendanceTracking.Add)]
	public Task<AttendanceRegisterAdjustmentResult> BulkAdjustAsync(AttendanceRegisterBulkAdjustRequest input) =>
		Adjustments.BulkAdjustAsync(input);
}
