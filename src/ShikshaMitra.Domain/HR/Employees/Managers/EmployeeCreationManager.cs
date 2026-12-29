using Microsoft.Extensions.Logging;
using ShikshaMitra.Common;
using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.HR.Employees;

public class EmployeeCreationManager(
	HrSchoolClock schoolClock,
	EmployeeCodeGenerator employeeCodeGenerator,
	EmployeeUserRoleManager userRoleManager,
	ILogger<EmployeeCreationManager> logger
) : DomainService
{
	public async Task<Employee> CreateEmployeeAsync(
		Guid userId,
		Guid roleId,
		string firstName,
		string lastName,
		string? middleName,
		string shortName,
		EmployeeStatusType employeeStatusType,
		DateOnly? dateOfBirth,
		string? familyCast = null,
		CastType? castType = null,
		GenderType? genderType = null,
		string? religion = null,
		MaritalStatusType? maritalStatus = null,
		string? bloodGroup = null,
		string? mobileNo = null,
		string? secondaryMobileNo = null,
		string? email = null,
		string? panNo = null,
		string? adharNo = null,
		string? address1 = null,
		string? address2 = null,
		string? address3 = null,
		string? department = null,
		string? designation = null,
		DateOnly? dateOfJoining = null,
		EmployeeGroupType? employeeGroup = null,
		string? qualification = null,
		string? identificationMark1 = null,
		string? city = null,
		State? state = null,
		Country? country = null,
		string? pinCode = null,
		Guid? shiftId = null
	)
	{
		if (!employeeGroup.HasValue)
		{
			throw new BusinessException(
				HRErrorCodes.EmployeeGroupRequired,
				"Staff group is required.");
		}

		logger.LogDebug(
			"[EmployeeManager] Creating staff: UserId={UserId}, RoleId={RoleId}, Name={FirstName} {LastName}",
			userId,
			roleId,
			firstName,
			lastName
		);

		var role = await userRoleManager.EnsureUserInRoleAsync(userId, roleId, employeeGroup);
		logger.LogDebug("[EmployeeManager] User validated: UserId={UserId}", userId);

		var employeeCode = await employeeCodeGenerator.GenerateAsync(
			dateOfJoining ?? await schoolClock.TodayAsync(),
			role
		);

		logger.LogInformation(
			"[EmployeeManager] Generated staff code: {EmployeeCode} for UserId={UserId}",
			employeeCode,
			userId
		);

		var employee = EmployeeFactory.CreateForUser(
			CurrentTenant.Id,
			userId,
			roleId,
			employeeCode,
			firstName,
			lastName,
			middleName,
			shortName,
			employeeStatusType,
			dateOfBirth,
			familyCast,
			castType,
			genderType,
			religion,
			maritalStatus,
			bloodGroup,
			mobileNo,
			secondaryMobileNo,
			email,
			panNo,
			adharNo,
			address1,
			address2,
			address3,
			department,
			designation,
			dateOfJoining,
			employeeGroup,
			qualification,
			identificationMark1,
			city,
			state,
			country,
			pinCode,
			shiftId
		);

		logger.LogInformation(
			"[EmployeeManager] Staff entity created: EmployeeId={EmployeeId}, EmployeeCode={EmployeeCode}, UserId={UserId}, RoleId={RoleId}",
			employee.Id,
			employee.EmployeeCode,
			userId,
			roleId
		);

		return employee;
	}
}
