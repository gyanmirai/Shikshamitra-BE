using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using Volo.Abp.Application.Dtos;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Settings.Dtos;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace ShikshaMitra.HttpApi.Controllers.Finance.Accounts.Settings;

[Area("finance")]
[Route("api/bank-accounts")]
public class BankAccountController : AbpController
{
	private readonly IBankAccountAppService _bankAccountAppService;

	public BankAccountController(IBankAccountAppService bankAccountAppService)
	{
		_bankAccountAppService = bankAccountAppService;
	}

	[HttpPost]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.Add)]
	public Task<BankAccountResponse> CreateAsync([FromQuery] Guid academicYearId, [FromBody] CreateBankAccountRequest input)
	{
		return _bankAccountAppService.CreateAsync(academicYearId, input);
	}

	[HttpGet]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.View)]
	public Task<PaginatedBankAccountResponse> GetListAsync(
		[FromQuery] Guid academicYearId,
		[FromQuery] int page = 1,
		[FromQuery] int pageSize = 10,
		[FromQuery] string? search = null,
		[FromQuery] bool includeInactive = true,
		[FromQuery] string? filters = null)
	{
		return _bankAccountAppService.GetListAsync(academicYearId, page, pageSize, search, includeInactive, filters);
	}

	[HttpGet("{bankAccountId}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.View)]
	public Task<BankAccountResponse> GetAsync(Guid bankAccountId)
	{
		return _bankAccountAppService.GetAsync(bankAccountId);
	}

	[HttpGet("{bankAccountId:guid}/document")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.View)]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public Task<BankAccountDocumentResponse> GetDocumentInfoAsync(Guid bankAccountId) =>
		_bankAccountAppService.GetDocumentInfoAsync(bankAccountId);

	[HttpGet("{bankAccountId:guid}/document/file")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.View)]
	[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
	public async Task<IActionResult> DownloadDocumentAsync(Guid bankAccountId)
	{
		var document = await _bankAccountAppService.DownloadDocumentAsync(bankAccountId);
		return File(document.Content, document.ContentType, document.FileName);
	}

	[HttpPut("{bankAccountId}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.Edit)]
	public Task<BankAccountResponse> UpdateAsync(Guid bankAccountId, [FromBody] UpdateBankAccountRequest input)
	{
		return _bankAccountAppService.UpdateAsync(bankAccountId, input);
	}

	[HttpGet("{bankAccountId:guid}/version-impact")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.Edit)]
	public Task<BankAccountVersionImpactResponse> GetVersionImpactAsync(Guid bankAccountId, [FromQuery] string bankName) =>
		_bankAccountAppService.GetVersionImpactAsync(bankAccountId, bankName);

	[HttpDelete("{bankAccountId}")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.Delete)]
	public Task DeleteAsync(Guid bankAccountId)
	{
		return _bankAccountAppService.DeleteAsync(bankAccountId);
	}

	[HttpPatch("{bankAccountId:guid}/status")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.ChangeStatus)]
	public Task<BankAccountResponse> UpdateStatusAsync(Guid bankAccountId, [FromBody] AccountSettingStatusUpdateRequest input) =>
		_bankAccountAppService.UpdateStatusAsync(bankAccountId, input);

	[HttpPut("{bankAccountId:guid}/default")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.Edit)]
	public Task<BankAccountResponse> SetDefaultAsync(Guid bankAccountId, [FromBody] SetDefaultBankAccountRequest input) =>
		_bankAccountAppService.SetDefaultAsync(bankAccountId, input);

	[HttpGet("{bankAccountId:guid}/versions")]
	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.View)]
	public Task<PagedResultDto<AccountSettingVersionHistoryItemDto>> GetVersionHistoryAsync(Guid bankAccountId,
		[FromQuery] int skipCount = 0, [FromQuery] int maxResultCount = 50) =>
		_bankAccountAppService.GetVersionHistoryAsync(bankAccountId, skipCount, maxResultCount);
}
