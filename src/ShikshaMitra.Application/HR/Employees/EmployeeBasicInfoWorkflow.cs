using ShikshaMitra.HR.WorkShifts;
using Microsoft.Extensions.Logging;
using ShikshaMitra.Common;
using ShikshaMitra.TenantSettings;
using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Employees;

[RemoteService(false)]
public class EmployeeBasicInfoWorkflow(
	IEmployeeRepository employeeRepository,
	EmployeeManager employeeManager,
	ILogger<EmployeeBasicInfoWorkflow> logger,
	EmployeeIdentifierUniquenessService identifierUniquenessService,
	EmployeeCreationContactGuard contactGuard,
	EmployeeIdentityCreationWorkflow identityCreationWorkflow,
	IEmployeeEmailService emailService,
	WorkShiftReferenceValidator shiftReferenceValidator, EmployeeShiftAssignmentManager shiftAssignments) : ApplicationService, ITransientDependency
{
	public async Task<EmployeeDto> CreateAsync(CreateEmployeeBasicInfoDto input)
	{
		logger.LogInformation("Starting staff creation for role {RoleId}.", input.RoleId);

		var contact = contactGuard.RequireContactDetails(input.Email, input.MobileNo);
		input.Email = contact.Email;
		input.MobileNo = contact.MobileNo;
		input.PanNo = EmployeeIdentifierNormalizer.NormalizePan(input.PanNo);
		input.AdharNo = EmployeeIdentifierNormalizer.NormalizeAdhar(input.AdharNo);
		await identifierUniquenessService.EnsurePanAndAdharAreUniqueAsync(input.PanNo, input.AdharNo);
		if (input.InitialWorkShiftAssignment == null) throw new BusinessException(HRErrorCodes.WorkShiftInvalid, "An initial work shift assignment is required.");
		input.ShiftId = input.InitialWorkShiftAssignment.WorkShiftId;
		await shiftReferenceValidator.EnsureExistsAsync(input.ShiftId);

		using var uow = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions { IsTransactional = true });
		try
		{
			var identity = await identityCreationWorkflow.CreateAsync(input);
			logger.LogInformation("Creating staff for user {UserId}.", identity.UserId);

			var employee = await employeeManager.CreateEmployeeAsync(
				userId: identity.UserId,
				roleId: input.RoleId,
				firstName: input.FirstName!,
				lastName: input.LastName!,
				middleName: input.MiddleName,
				shortName: input.ShortName!,
				employeeStatusType: input.EmployeeStatusType,
				dateOfBirth: input.DateOfBirth,
				familyCast: input.FamilyCast,
				castType: input.CastType,
				genderType: input.GenderType,
				religion: input.Religion,
				maritalStatus: input.MaritalStatus,
				bloodGroup: input.BloodGroup,
				mobileNo: input.MobileNo,
				secondaryMobileNo: input.SecondaryMobileNo,
				email: input.Email,
				panNo: input.PanNo,
				adharNo: input.AdharNo,
				address1: input.Address1,
				address2: input.Address2,
				address3: input.Address3,
				department: input.Department,
				designation: input.Designation,
				dateOfJoining: input.DateOfJoining,
				employeeGroup: input.EmployeeGroup,
				qualification: input.Qualification,
				identificationMark1: input.IdentificationMark1,
				city: input.City,
				state: input.State,
				country: input.Country,
				pinCode: input.PinCode,
				shiftId: input.ShiftId);

			employee = await employeeRepository.InsertAsync(employee, autoSave: true);
			await shiftAssignments.InitializeAsync(employee, input.InitialWorkShiftAssignment!.WorkShiftId, input.InitialWorkShiftAssignment.EffectiveFrom);

			var fullName = $"{input.FirstName} {input.LastName}".Trim();
			await emailService.ScheduleWelcomeAsync(uow, CurrentTenant, logger, employee.Id, input.Email,
				fullName, identity.Username, identity.Password);
			await uow.CompleteAsync();

			return ObjectMapper.Map<Employee, EmployeeDto>(employee);
		}
		catch (BusinessException ex)
		{
			logger.LogWarning("Staff creation validation failed ({Code}).", ex.Code);
			throw;
		}
		catch (Exception ex)
		{
			logger.LogError("Staff creation failed ({FailureType}).", ex.GetType().Name);
			throw;
		}
	}

	public async Task<EmployeeDto> UpdateAsync(Guid employeeId, UpdateEmployeeBasicInfoDto input)
	{
		input.PanNo = EmployeeIdentifierNormalizer.NormalizePan(input.PanNo);
		input.AdharNo = EmployeeIdentifierNormalizer.NormalizeAdhar(input.AdharNo);
		await identifierUniquenessService.EnsurePanAndAdharAreUniqueAsync(input.PanNo, input.AdharNo, employeeId);


		var employee = await employeeManager.UpdateEmployeeAsync(
			employeeId,
			firstName: input.FirstName!,
			lastName: input.LastName!,
			middleName: input.MiddleName,
			shortName: input.ShortName!,
			employeeStatusType: input.EmployeeStatusType,
			dateOfBirth: input.DateOfBirth,
			familyCast: input.FamilyCast,
			castType: input.CastType,
			genderType: input.GenderType,
			religion: input.Religion,
			maritalStatus: input.MaritalStatus,
			bloodGroup: input.BloodGroup,
			mobileNo: input.MobileNo,
			secondaryMobileNo: input.SecondaryMobileNo,
			email: input.Email,
			panNo: input.PanNo,
			adharNo: input.AdharNo,
			address1: input.Address1,
			address2: input.Address2,
			address3: input.Address3,
			department: input.Department,
			designation: input.Designation,
			dateOfJoining: input.DateOfJoining,
			employeeGroup: input.EmployeeGroup,
			qualification: input.Qualification,
			roleId: input.RoleId,
			identificationMark1: input.IdentificationMark1,
			city: input.City,
			state: input.State,
			country: input.Country,
			pinCode: input.PinCode,
			shiftId: (await employeeRepository.GetAsync(employeeId)).ShiftId);

		employee = await employeeRepository.UpdateAsync(employee);
		return ObjectMapper.Map<Employee, EmployeeDto>(employee);
	}
}
