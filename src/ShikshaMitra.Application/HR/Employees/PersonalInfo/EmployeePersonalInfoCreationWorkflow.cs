using ShikshaMitra.HR.WorkShifts;
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Common;
using ShikshaMitra.TenantSettings;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees.PersonalInfo;

public partial class EmployeePersonalInfoCreationWorkflow(
	IEmployeeRepository employeeRepository,
	EmployeeManager employeeManager,
	EmployeeUserRoleManager roles,
	EmployeeIdentityUniquenessChecker identityUniquenessChecker,
	EmployeePersonalInfoUserAccountCreator userAccountCreator,
	EmployeePersonalInfoProjection personalInfoProjection,
	EmployeePersonalInfoPostCommitEffects postCommitEffects,
	EmployeePersonalInfoPolicyOverrideWriter policyOverrideWriter,
	EmployeeCreationContactGuard contactGuard,
	EmployeeRehireCoordinator rehire,
	WorkShiftReferenceValidator shiftReferenceValidator,
	EmployeeShiftAssignmentManager shiftAssignments,
	ICurrentTenant currentTenant,
	IUnitOfWorkManager unitOfWorkManager,
	ILogger<EmployeePersonalInfoCreationWorkflow> logger) : ITransientDependency
{
	private const int MaxEmployeeCodeInsertAttempts = 5;
	private static readonly ConcurrentDictionary<string, SemaphoreSlim> CreationLocks = new();

	public async Task<EmployeePersonalInfoDto> CreateAsync(
		CreateEmployeePersonalInfoDto input,
		string? profilePictureFileName,
		byte[]? profilePictureContent)
	{
		return await CreateAsync(
			input,
			profilePictureFileName,
			profilePictureContent,
			useCurrentUnitOfWork: input.PreviousEmploymentId.HasValue);
	}

	public async Task<EmployeePersonalInfoDto> CreateInCurrentUnitOfWorkAsync(
		CreateEmployeePersonalInfoDto input,
		string? profilePictureFileName,
		byte[]? profilePictureContent)
	{
		// Application finalization cannot authorize a change to an earlier employment.
		if (input.PreviousEmploymentId.HasValue) throw new BusinessException(HRErrorCodes.EmployeeRehireNotAllowed);
		if (unitOfWorkManager.Current is null)
		{
			throw new InvalidOperationException(
				"Atomic staff creation requires an active unit of work.");
		}

		return await CreateAsync(
			input,
			profilePictureFileName,
			profilePictureContent,
			useCurrentUnitOfWork: true);
	}

	private async Task<EmployeePersonalInfoDto> CreateAsync(
		CreateEmployeePersonalInfoDto input,
		string? profilePictureFileName,
		byte[]? profilePictureContent,
		bool useCurrentUnitOfWork)
	{
		await policyOverrideWriter.CheckAccessAsync(input.PolicyOverride);
		input.EmployeeStatusType = EmployeeStatusType.Inactive;
		// Reject a forbidden selection before creating the linked account. The write checks it again.
		await roles.EnsureRoleIsAssignableAsync(input.RoleId, input.EmployeeGroup);
		var contact = contactGuard.RequireContactDetails(input.Email, input.MobileNo);
		input.Email = contact.Email;
		input.MobileNo = contact.MobileNo;
		input.PanNo = EmployeeIdentityUniquenessChecker.NormalizePan(input.PanNo)!;
		if (!input.PreviousEmploymentId.HasValue)
			await identityUniquenessChecker.EnsurePanAndAdharAreUniqueAsync(input.PanNo, input.AdharNo);
		if (input.InitialWorkShiftAssignment == null) throw new BusinessException(HRErrorCodes.WorkShiftInvalid, "An initial work shift assignment is required.");
		input.ShiftId = input.InitialWorkShiftAssignment.WorkShiftId;
		await shiftReferenceValidator.EnsureExistsAsync(input.ShiftId);

		Employee employee;
		EmployeePersonalInfoUserAccount? userAccount = null;
		var creationLock = CreationLocks.GetOrAdd(BuildCreationLockKey(), _ => new SemaphoreSlim(1, 1));
		await creationLock.WaitAsync();
		try
		{
			if (input.PreviousEmploymentId is Guid previous)
				await rehire.ReserveAsync(previous, input);
			userAccount = await userAccountCreator.CreateAsync(input);
			employee = useCurrentUnitOfWork
				? await CreateAndInsertEmployeeAsync(userAccount.User.Id, input)
				: await CreateAndInsertEmployeeWithRetryAsync(userAccount.User.Id, input);
		}
		catch
		{
			if (userAccount != null && !input.PreviousEmploymentId.HasValue)
			{
				await userAccountCreator.DeleteAfterEmployeeCreationFailureAsync(userAccount.User);
			}
			throw;
		}
		finally
		{
			creationLock.Release();
		}

		if (useCurrentUnitOfWork)
		{
			var employeeDto = await personalInfoProjection.ToPersonalInfoDtoAsync(
				await employeeRepository.GetAsync(employee.Id));
			// Only this caller has also been authorized to see the former employment.
			employeeDto.PreviousEmploymentId = input.PreviousEmploymentId;
			postCommitEffects.Register(
				employee,
				employeeDto,
				input,
				userAccount,
				profilePictureFileName,
				profilePictureContent);
			return employeeDto;
		}

		await postCommitEffects.ExecuteAsync(
			employee,
			input,
			userAccount,
			profilePictureFileName,
			profilePictureContent);

		return await personalInfoProjection.ToPersonalInfoDtoAsync(await employeeRepository.GetAsync(employee.Id));
	}
}
