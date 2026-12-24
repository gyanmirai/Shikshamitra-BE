using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using ShikshaMitra.HR;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.HR.Employees.PersonalInfo;

public class EmployeePersonalInfoUserAccountCreator(
	IdentityUserManager userManager,
	IIdentityUserRepository userRepository,
	ILookupNormalizer lookupNormalizer,
	IGuidGenerator guidGenerator,
	ICurrentTenant currentTenant,
	ILogger<EmployeePersonalInfoUserAccountCreator> logger) : ITransientDependency
{
	public async Task<EmployeePersonalInfoUserAccount> CreateAsync(CreateEmployeePersonalInfoDto input)
	{
		var normalizedEmail = lookupNormalizer.NormalizeEmail(input.Email);
		var existingUserByEmail = await userRepository.FindByNormalizedEmailAsync(normalizedEmail);
		if (existingUserByEmail != null)
		{
			throw new BusinessException(HRErrorCodes.EmployeeEmailAlreadyExists);
		}

		var username = EmployeeLoginCredentials.CreateUsername(input.FirstName);

		var user = new IdentityUser(guidGenerator.Create(), username, input.Email, currentTenant.Id);
		if (input.PreviousEmploymentId.HasValue) user.SetIsActive(false);
		user.Name = input.FirstName;
		user.Surname = input.LastName;
		user.SetEmailConfirmed(true);
		user.SetPhoneNumber(input.MobileNo, false);
		user.SetShouldChangePasswordOnNextLogin(true);

		var userCreateResult = await userManager.CreateAsync(user);
		if (!userCreateResult.Succeeded)
		{
			var errors = string.Join(", ", userCreateResult.Errors.Select(e => e.Code));
			logger.LogError("Staff account creation failed for user {UserId}.", user.Id);
			throw new BusinessException(HRErrorCodes.EmployeeUserCreationFailed).WithData("details", errors);
		}

		if (input.PreviousEmploymentId.HasValue) return new EmployeePersonalInfoUserAccount(user, null);
		return new EmployeePersonalInfoUserAccount(user, new EmployeeAccountSetup(
			user.Id, user.TenantId, username, await userManager.GeneratePasswordResetTokenAsync(user)));
	}

	public async Task DeleteAfterEmployeeCreationFailureAsync(IdentityUser user)
	{
		IdentityResult deleteResult;
		try
		{
			deleteResult = await userManager.DeleteAsync(user);
		}
		catch (Exception ex)
		{
			logger.LogWarning("Staff account cleanup failed for user {UserId} ({FailureType}).", user.Id, ex.GetType().Name);
			return;
		}

		if (deleteResult.Succeeded)
		{
			return;
		}

		logger.LogWarning("Staff account cleanup was rejected for user {UserId}.", user.Id);
	}
}

public sealed record EmployeePersonalInfoUserAccount(
	IdentityUser User,
	EmployeeAccountSetup? Setup);
