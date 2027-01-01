using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.HR.Audit;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.RunPayroll;

public class PayrollApprovalSettingsWorkflow(PayrollApprovalAccess access, Lazy<IPayrollInputRevisionStore> revisions,
	IRepository<PayrollApprovalSettings, Guid> settings, Lazy<IRepository<PayrollSubmission, Guid>> submissions,
	PayrollSectionScope sectionScope, PayrollAcademicYearScopeResolver academicYears, IUnitOfWorkManager units, Lazy<HrAuditWriter> audit)
	: ITransientDependency
{
	internal async Task<PayrollApprovalSettingsDto> GetAsync()
	{
		var dto = ToDto(await access.PeekSettingsAsync());
		return await access.CanManageAsync() ? await ForManagerAsync(dto) : dto;
	}

	internal Task<PayrollApprovalSettingsDto> ConfigureWorkflowAsync(ConfigurePayrollWorkflowCommand command) =>
		ChangeAsync("configure-workflow", command, async current =>
		{
			var routes = await ValidateRoutesAsync(command.SectionRoutes);
			current.ConfigureWorkflow(command.Mode, command.ApproverId, command.AlternateApproverId, command.AllowSelfFinalization, routes);
			if (current.ApproverId.HasValue) await EnsureApproversAsync(current);
		});

	internal Task<PayrollApprovalSettingsDto> ConfigureAsync(ConfigurePayrollApprovalCommand command) =>
		ChangeAsync("configure", command, async current =>
		{
			await EnsureApproverAsync(command.ApproverId);
			current.Configure(command.ApproverId, command.AllowSelfFinalization);
		});

	internal async Task<PayrollSectionOptionsDto> GetSectionOptionsAsync()
	{
		if (!await access.CanManageAsync()) throw new AbpAuthorizationException();
		return await sectionScope.GetOptionsAsync();
	}

	internal async Task<List<PayrollSectionAssignmentOptionDto>> GetSectionAssignmentsAsync(PayrollSectionAssignmentInput input)
	{
		var ids = input.EmployeeIds;
		if (ids.Count == 0 || ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Count)
			throw new BusinessException("PAYROLL_SUBMISSION_SELECTION_INVALID");
		if (!await access.CoversAsync(access.ActorId, ids)) throw new AbpAuthorizationException();
		var setting = await access.ReadSettingsAsync();
		if (setting?.Mode is not (PayrollApprovalSettings.SectionReview or PayrollApprovalSettings.Combined))
			throw new BusinessException("PAYROLL_WORKFLOW_NOT_ACTIVE");
		var (year, month, _) = PayrollRunRules.ParseMonth(input.Month);
		var academicYear = await academicYears.ResolveAsync(input.AcademicYearId, year, month)
			?? throw new BusinessException("PAYROLL_SECTION_ACADEMIC_YEAR_REQUIRED");
		return await sectionScope.GetAssignmentOptionsAsync(access.ActorId, ids, academicYear, access.SectionRoutes(setting));
	}

	internal Task<PayrollApprovalSettingsDto> ConfigureSectionsAsync(ConfigurePayrollSectionsCommand command) =>
		ChangeAsync("configure-sections", command, async current =>
			current.ConfigureSections(await ValidateRoutesAsync(command.SectionRoutes)));

	private async Task<string?> ValidateRoutesAsync(List<PayrollSectionRouteDto>? routes)
	{
		if (routes == null) throw new BusinessException("PAYROLL_SECTION_ROUTE_INVALID");
		if (routes.Count == 0) return null;

		var options = await sectionScope.GetOptionsAsync();
		var stageIds = options.Stages.Select(stage => stage.Id).ToHashSet();
		var roleIds = options.Roles.Select(role => role.Id).ToHashSet();
		if (routes.Any(route => route == null || !stageIds.Contains(route.StageId) || !roleIds.Contains(route.RoleId)) ||
			routes.Count != routes.Select(route => route.StageId).Distinct().Count())
			throw new BusinessException("PAYROLL_SECTION_ROUTE_INVALID");

		return JsonSerializer.Serialize(routes.OrderBy(route => route.StageId));
	}

	internal Task<PayrollApprovalSettingsDto> ChangeModeAsync(string action, PayrollApprovalSettingsCommand command) =>
		ChangeAsync(action, command, async current =>
		{
			if (action is "activate" or "resume") await EnsureApproversAsync(current);
			current.Transition(action);
		});

	private async Task<PayrollApprovalSettingsDto> ChangeAsync(string action, PayrollApprovalSettingsCommand command,
		Func<PayrollApprovalSettings, Task> change)
	{
		using var unit = units.Begin(requiresNew: true, isTransactional: true);
		await revisions.Value.LockAsync();
		if (!await access.CanManageAsync()) throw new AbpAuthorizationException();
		if (string.IsNullOrWhiteSpace(command.Reason)) throw new BusinessException("PAYROLL_CHANGE_REASON_REQUIRED");
		var stored = await access.ReadSettingsAsync();
		var current = stored ?? new PayrollApprovalSettings(access.TenantId);
		if (current.Version != command.ExpectedVersion) throw new BusinessException("PAYROLL_SETTINGS_VERSION_CONFLICT");
		// Pausing and resuming preserve active assignments. Other changes require an idle workflow.
		if (action is not ("pause" or "resume") && await submissions.Value.AnyAsync(batch => batch.TenantId == current.TenantId &&
			(batch.State == PayrollSubmission.Pending || batch.State == PayrollSubmission.Waiting)))
			throw new BusinessException("PAYROLL_WORKFLOW_BATCHES_PENDING");

		await change(current);
		if (stored == null) await settings.InsertAsync(current);
		else await settings.UpdateAsync(current);
		var dto = ToDto(current);
		await audit.Value.WriteAsync(null, "payroll_approval_settings", current.Id, "Payroll approval settings", action,
			"Updated payroll approval settings.", command.Reason.Trim(), context: new
			{
				dto.Mode, dto.Version, dto.ApproverId, dto.AlternateApproverId, dto.SectionRoutes,
				dto.AllowSelfFinalization, dto.Paused
			});
		var response = await ForManagerAsync(dto);
		await unit.CompleteAsync();
		return response;
	}

	private async Task<PayrollApprovalSettingsDto> ForManagerAsync(PayrollApprovalSettingsDto dto)
	{
		var names = await sectionScope.GetUserNamesAsync(new[] { dto.ApproverId, dto.AlternateApproverId }.OfType<Guid>().ToArray());
		return dto with
		{
			CanManage = true,
			ApproverName = dto.ApproverId is Guid primary ? names.GetValueOrDefault(primary) : null,
			AlternateApproverName = dto.AlternateApproverId is Guid alternate ? names.GetValueOrDefault(alternate) : null
		};
	}

	private async Task EnsureApproversAsync(PayrollApprovalSettings current)
	{
		await EnsureApproverAsync(current.ApproverId);
		if (current.AlternateApproverId.HasValue) await EnsureApproverAsync(current.AlternateApproverId);
	}

	private async Task EnsureApproverAsync(Guid? id)
	{
		if (id == null || !await access.CanBeDesignatedApproverAsync(id.Value))
			throw new BusinessException("PAYROLL_APPROVER_PERMISSION_REQUIRED");
	}

	private PayrollApprovalSettingsDto ToDto(PayrollApprovalSettings? setting) =>
		new(setting?.Mode == PayrollApprovalSettings.CombinedPaused ? PayrollApprovalSettings.Combined : setting?.Mode ?? PayrollApprovalSettings.Legacy,
			setting?.Version ?? 0, setting?.ApproverId, setting?.AllowSelfFinalization ?? false, access.SectionRoutes(setting),
			setting?.AlternateApproverId, setting?.IsPaused ?? false);
}
