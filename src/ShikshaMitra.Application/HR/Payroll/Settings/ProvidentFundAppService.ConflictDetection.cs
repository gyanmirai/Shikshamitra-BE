using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Permissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.HR.PayrollManagement_SettingsPfRule;

namespace ShikshaMitra.HR.Payroll.Settings;

public partial class ProvidentFundAppService
{
	private async Task EnsureCodeAvailableAsync(string code, Guid? excludeId = null)
	{
		if (await _providentFundRepository.IsCodeExistsAsync(code, excludeId))
		{
			throw new BusinessException(HRErrorCodes.ProvidentFundCodeAlreadyExists)
				.WithData("code", code);
		}
	}

	private async Task EnsureNameAvailableAsync(string name, Guid? excludeId = null)
	{
		if (await _providentFundRepository.IsNameExistsAsync(name, excludeId))
		{
			throw new BusinessException(HRErrorCodes.ProvidentFundNameAlreadyExists)
				.WithData("name", name);
		}
	}

	private static bool IsProvidentFundCodeUniqueViolation(Exception exception)
	{
		const string indexName = "IX_ProvidentFunds_TenantId_Code";
		const string tableHint = "AppProvidentFunds";

		for (var ex = exception; ex != null; ex = ex.InnerException!)
		{
			var message = ex.Message;
			if (string.IsNullOrEmpty(message))
			{
				continue;
			}

			if (message.Contains(indexName, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}

			if (message.Contains(tableHint, StringComparison.OrdinalIgnoreCase)
				&& message.Contains("duplicate", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}

			if (message.Contains("23505", StringComparison.Ordinal)
				&& (message.Contains(tableHint, StringComparison.OrdinalIgnoreCase)
					|| message.Contains(indexName, StringComparison.OrdinalIgnoreCase)))
			{
				return true;
			}
		}

		return false;
	}

	private static bool IsProvidentFundNameUniqueViolation(Exception exception)
	{
		const string indexName = "IX_ProvidentFunds_TenantId_Name";
		const string tableHint = "AppProvidentFunds";

		for (var ex = exception; ex != null; ex = ex.InnerException!)
		{
			var message = ex.Message;
			if (string.IsNullOrEmpty(message))
			{
				continue;
			}

			if (message.Contains(indexName, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}

			if (message.Contains(tableHint, StringComparison.OrdinalIgnoreCase)
				&& message.Contains("duplicate", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}

			if (message.Contains("23505", StringComparison.Ordinal)
				&& (message.Contains(tableHint, StringComparison.OrdinalIgnoreCase)
					|| message.Contains(indexName, StringComparison.OrdinalIgnoreCase)))
			{
				return true;
			}
		}

		return false;
	}
}
