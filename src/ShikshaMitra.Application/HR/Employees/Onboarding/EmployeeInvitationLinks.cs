using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System;
using Microsoft.Extensions.Logging;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Encryption;
using Volo.Abp;

namespace ShikshaMitra.HR.Employees.Onboarding;

public class EmployeeInvitationLinks(
	IRepository<EmployeeApplication, Guid> applicationRepository,
	IDataFilter dataFilter,
	IAsyncQueryableExecuter queries,
	IStringEncryptionService stringEncryptionService,
	ILogger<EmployeeInvitationLinks> logger) : ITransientDependency
{
	internal async Task<EmployeeApplication> GetApplicationByTokenAsync(string token)
	{
		if (string.IsNullOrWhiteSpace(token))
		{
			throw new BusinessException(HRErrorCodes.EmployeeApplicationTokenInvalid);
		}

		var tokenHash = HashToken(token);
		using (dataFilter.Disable<IMultiTenant>())
		{
			var query = await applicationRepository.GetQueryableAsync();
			var application = await queries.FirstOrDefaultAsync(query.Where(x => x.TokenHash == tokenHash));
			return application ?? throw new BusinessException(HRErrorCodes.EmployeeApplicationTokenInvalid);
		}
	}

	internal static string CreatePublicPath(string token) => $"/employee-application#token={token}";

	internal static string CreateRawToken()
	{
		var bytes = RandomNumberGenerator.GetBytes(32);
		return Convert.ToBase64String(bytes)
			.TrimEnd('=')
			.Replace('+', '-')
			.Replace('/', '_');
	}

	internal static string HashToken(string token)
	{
		var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim()));
		return Convert.ToHexString(hash).ToLowerInvariant();
	}

	internal string? CreatePublicPathFromStoredToken(EmployeeApplication application)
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
			logger.LogWarning(
				ex,
				"Staff application {ApplicationId} has an encrypted invite token that could not be decrypted.",
				application.Id);
			return null;
		}
	}

	internal string? Protect(string token) => stringEncryptionService.Encrypt(token);
}
