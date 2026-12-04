using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security.UserScope;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.SettingManagement;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll.SalarySlips;

[RemoteService(false)]
public class PayrollRegisterLayoutAppService(
	IRepository<PayslipSettings, Guid> payslipSettings,
	ISettingManager preferences,
	HrReportingAccess reports,
	HrUserScopeAccessService scopes,
	IPermissionChecker permissions,
	IPayrollInputRevisionStore payrollFence,
	PayrollDocumentSchoolService school) : ApplicationService, IPayrollRegisterLayoutAppService
{
	public async Task<PayrollRegisterLayoutsDto> GetAsync()
	{
		var (tenantId, userId) = await RequireRegisterAccessAsync();
		var shared = await payslipSettings.FindAsync(tenantId);
		var personal = await ReadPersonalAsync(userId);
		return new(
			new((shared?.GetPresentation().RegisterColumns ?? []).Where(SalaryDocumentPresentation.Columns.Contains).Distinct().ToArray(),
				shared?.ConcurrencyStamp),
			personal == null ? null : personal with { Columns = personal.Columns.Where(SalaryDocumentPresentation.Columns.Contains).Distinct().ToArray() },
			await CanManageSchoolAsync(tenantId, userId));
	}

	[UnitOfWork(true)]
	public virtual async Task<PayrollRegisterSavedLayout> SavePersonalAsync(PayrollRegisterSavedLayout input)
	{
		var (_, userId) = await RequireRegisterAccessAsync();
		ValidateColumns(input);
		await payrollFence.LockAsync();
		var before = await ReadPersonalAsync(userId);
		EnsureCurrentStamp(before?.ConcurrencyStamp, input.ConcurrencyStamp);
		var saved = input with { ConcurrencyStamp = GuidGenerator.Create().ToString("N") };
		await preferences.SetForUserAsync(userId, PayrollRegisterLayoutSetting.Name, JsonSerializer.Serialize(saved), forceToSet: true);
		return saved;
	}

	[UnitOfWork(true)]
	public virtual async Task<PayrollRegisterSavedLayout> SaveSchoolAsync(PayrollRegisterSavedLayout input)
	{
		var (tenantId, userId) = await RequireRegisterAccessAsync();
		if (!await CanManageSchoolAsync(tenantId, userId)) throw new AbpAuthorizationException();
		ValidateColumns(input);
		await payrollFence.LockAsync();
		var before = await payslipSettings.FindAsync(tenantId);
		EnsureCurrentStamp(before?.ConcurrencyStamp, input.ConcurrencyStamp);
		var record = before ?? new PayslipSettings(tenantId);
		var columns = input.Columns.ToList();
		if (before == null)
		{
			var details = await school.ReadAsync();
			record.Configure(details.Name, details.Address, false, GuidGenerator.Create(), new() { RegisterColumns = columns });
			await payslipSettings.InsertAsync(record, autoSave: true);
		}
		else
		{
			record.SetRegisterColumns(columns, GuidGenerator.Create());
			await payslipSettings.UpdateAsync(record, autoSave: true);
		}
		return new(columns, record.ConcurrencyStamp);
	}

	private async Task<(Guid TenantId, Guid UserId)> RequireRegisterAccessAsync()
	{
		if (CurrentTenant.Id is not { } tenantId || CurrentUser.Id is not { } userId)
			throw new AbpAuthorizationException();
		await reports.EnsureAsync(HrReportDataSources.PayrollRegister, userId);
		var scope = await scopes.GetUserScopeAsync(userId);
		if (scope.TenantId != tenantId) throw new AbpAuthorizationException();
		return (tenantId, userId);
	}

	private async Task<bool> CanManageSchoolAsync(Guid tenantId, Guid userId)
	{
		var scope = await scopes.GetUserScopeAsync(userId);
		return scope.TenantId == tenantId && HrUserScopeAccess.HasHrWideAccess(scope) &&
			await permissions.IsGrantedAsync(await reports.PrincipalAsync(userId),
				ShikshaMitraSubmodulePermissions.HR.PayrollManagement_GenerateSalarySlip.Add);
	}

	private async Task<PayrollRegisterSavedLayout?> ReadPersonalAsync(Guid userId)
	{
		var value = await preferences.GetOrNullForUserAsync(PayrollRegisterLayoutSetting.Name, userId, fallback: false);
		return value == null ? null : JsonSerializer.Deserialize<PayrollRegisterSavedLayout>(value);
	}

	private static void ValidateColumns(PayrollRegisterSavedLayout input)
	{
		if (input?.Columns == null || input.Columns.Count is < 1 || input.Columns.Count > SalaryDocumentPresentation.Columns.Count ||
			input.Columns.Any(column => !SalaryDocumentPresentation.Columns.Contains(column)) ||
			input.Columns.Distinct().Count() != input.Columns.Count)
			throw HrReportingEngine.Invalid("Choose distinct payroll register columns.");
	}

	private static void EnsureCurrentStamp(string? current, string? supplied)
	{
		if (current != supplied) throw new BusinessException(HRErrorCodes.PayslipConflict);
	}
}
