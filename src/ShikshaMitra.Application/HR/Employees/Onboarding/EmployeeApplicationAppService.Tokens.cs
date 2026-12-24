using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees.Onboarding;

public partial class EmployeeApplicationAppService
{
	private async Task<EmployeeApplication> GetApplicationByTokenAsync(string token)
	{
		if (string.IsNullOrWhiteSpace(token))
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationTokenInvalid);
		}

		var tokenHash = HashToken(token);
		using (dataFilter.Disable<IMultiTenant>())
		{
			var query = await applicationRepository.GetQueryableAsync();
			var application = await AsyncExecuter.FirstOrDefaultAsync(query.Where(x => x.TokenHash == tokenHash));
			return application ?? throw new BusinessException(HRErrorCodes.EmployeeApplicationTokenInvalid);
		}
	}

	private static string CreatePublicPath(string token) => $"/employee-application#token={token}";

	private static string CreateRawToken()
	{
		var bytes = RandomNumberGenerator.GetBytes(32);
		return Convert.ToBase64String(bytes)
			.TrimEnd('=')
			.Replace('+', '-')
			.Replace('/', '_');
	}

	private static string HashToken(string token)
	{
		var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim()));
		return Convert.ToHexString(hash).ToLowerInvariant();
	}

	private string? CreatePublicPathFromStoredToken(EmployeeApplication application)
	{
		if (string.IsNullOrWhiteSpace(application.EncryptedToken))
		{
			return null;
		}

		try
		{
			var token = stringEncryptionService.Decrypt(application.EncryptedToken);
			return string.IsNullOrWhiteSpace(token) ? null : CreatePublicPath(token);
		}
		catch (Exception ex)
		{
			Logger.LogWarning(
				ex,
				"Staff application {ApplicationId} has an encrypted invite token that could not be decrypted.",
				application.Id);
			return null;
		}
	}
}
