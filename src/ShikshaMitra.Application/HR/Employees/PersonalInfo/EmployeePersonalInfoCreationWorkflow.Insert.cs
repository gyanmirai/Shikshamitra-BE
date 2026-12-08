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

public partial class EmployeePersonalInfoCreationWorkflow
{
	private string BuildCreationLockKey()
	{
		var tenantKey = currentTenant.Id?.ToString("N") ?? "host";
		return tenantKey;
	}

	private async Task<Employee> CreateAndInsertEmployeeWithRetryAsync(
		Guid userId,
		CreateEmployeePersonalInfoDto input)
	{
		for (var attempt = 1; attempt <= MaxEmployeeCodeInsertAttempts; attempt++)
		{
			try
			{
				using var uow = unitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true });
				var employee = await CreateAndInsertEmployeeAsync(userId, input);
				await uow.CompleteAsync();
				return employee;
			}
			catch (Exception ex) when (IsEmployeeCodeUniqueConstraintViolation(ex) && attempt < MaxEmployeeCodeInsertAttempts)
			{
				logger.LogWarning(
					ex,
					"Staff code collision detected for {Email}. Retrying create flow (attempt {Attempt}/{MaxAttempts}).",
					input.Email,
					attempt + 1,
					MaxEmployeeCodeInsertAttempts);
			}
		}

		throw new InvalidOperationException("Staff creation retry loop exited unexpectedly.");
	}

	private async Task<Employee> CreateAndInsertEmployeeAsync(
		Guid userId,
		CreateEmployeePersonalInfoDto input)
	{
		var employee = await employeeManager.CreateEmployeeAsync(
			userId: userId, roleId: input.RoleId,
			firstName: input.FirstName, lastName: input.LastName,
			middleName: input.MiddleName, shortName: input.ShortName!,
			employeeStatusType: input.EmployeeStatusType, dateOfBirth: input.DateOfBirth,
			familyCast: input.FamilyCaste, castType: input.CastType,
			genderType: input.GenderType, religion: input.Religion,
			maritalStatus: input.MaritalStatus, bloodGroup: input.BloodGroup,
			mobileNo: input.MobileNo, secondaryMobileNo: input.SecondaryMobileNo,
			email: input.Email, panNo: input.PanNo, adharNo: input.AdharNo,
			address1: input.Address1, address2: input.Address2,
			address3: input.Address3, department: input.Department,
			designation: input.Designation, dateOfJoining: input.DateOfJoining,
			employeeGroup: input.EmployeeGroup, qualification: input.Qualification,
			identificationMark1: input.IdentificationMark1, city: input.City,
			state: input.State, country: input.Country, pinCode: input.Pincode,
			shiftId: input.ShiftId);

		employee = await employeeRepository.InsertAsync(employee, autoSave: true);
		await shiftAssignments.InitializeAsync(employee, input.InitialWorkShiftAssignment!.WorkShiftId, input.InitialWorkShiftAssignment.EffectiveFrom);
		if (input.PolicyOverride != null)
		{
			await policyOverrideWriter.ApplyAsync(employee, input.PolicyOverride);
		}

		return employee;
	}

	private static bool IsEmployeeCodeUniqueConstraintViolation(Exception exception)
	{
		for (var current = exception; current != null; current = current.InnerException)
		{
			var message = current.Message;
			if (
				message.Contains("IX_Employees_TenantId_EmployeeCode_Unique", StringComparison.OrdinalIgnoreCase) ||
				message.Contains("AppEmployees.TenantId, AppEmployees.EmployeeCode", StringComparison.OrdinalIgnoreCase) ||
				message.Contains("duplicate key value violates unique constraint", StringComparison.OrdinalIgnoreCase) ||
				message.Contains("Cannot insert duplicate key row", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}

		return false;
	}
}
