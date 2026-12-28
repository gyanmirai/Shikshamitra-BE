using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR;
using ShikshaMitra.TenantSettings;
using System;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.HR.Employees.PersonalInfo;

[RemoteService(false)]
[Authorize]
public class EmployeePersonalInfoAppService(
	IEmployeeRepository employeeRepository,
	IEmployeeFamilyMemberRepository familyMemberRepository,
	EmployeeManager employeeManager,
	EmployeeDocumentManager documents,
	EmployeePersonalInfoCreationWorkflow creationWorkflow,
	EmployeeIdentityUniquenessChecker identityUniquenessChecker,
	IEmployeeAuthorizationService access,
	EmployeePersonalInfoProjection personalInfoProjection
)
	: ApplicationService, IEmployeePersonalInfoAppService
{
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Add)]
	public async Task<EmployeePersonalInfoDto> CreateAsync(CreateEmployeePersonalInfoDto input)
	{
		return await creationWorkflow.CreateAsync(input, null, null);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Add)]
	public async Task<EmployeePersonalInfoDto> CreateWithProfilePictureAsync(
		CreateEmployeePersonalInfoDto input,
		string profilePictureFileName,
		byte[] profilePictureContent)
	{
		return await creationWorkflow.CreateAsync(input, profilePictureFileName, profilePictureContent);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View)]
	public async Task<EmployeePersonalInfoDto> GetAsync(Guid id)
	{
		await access.CheckEmployeeAccessAsync(id, requireOwnership: true);
		var employee = await employeeRepository.GetAsync(id);
		var dto = await personalInfoProjection.ToPersonalInfoDtoAsync(employee);
		if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit))
		{
			dto.PanNo = string.Empty;
			dto.AdharNo = string.Empty;
		}
		return dto;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	public async Task<EmployeePersonalInfoDto> UpdateAsync(Guid id, UpdateEmployeePersonalInfoDto input)
	{
		await access.CheckEmployeeModifyAccessAsync(id);
		var existingEmployee = await employeeRepository.GetAsync(id);
		EnsureEmailUnchanged(existingEmployee.Email, input.Email);
		var panNo = ResolvePanNo(input.PanNo, existingEmployee.PanNo);
		var adharNo = ResolveAdharNo(input.AdharNo, existingEmployee.AdharNo);
		await identityUniquenessChecker.EnsurePanAndAdharAreUniqueAsync(panNo, adharNo, id);


		var employee = await employeeManager.UpdateEmployeeAsync(
			employeeId: id,
			firstName: input.FirstName!,
			lastName: input.LastName!,
			middleName: input.MiddleName,
			shortName: input.ShortName!,
			employeeStatusType: existingEmployee.EmployeeStatusType ?? EmployeeStatusType.Active,
			dateOfBirth: input.DateOfBirth,
			familyCast: input.FamilyCaste,
			castType: input.CastType,
			genderType: input.GenderType,
			religion: input.Religion,
			maritalStatus: input.MaritalStatus,
			bloodGroup: input.BloodGroup,
			mobileNo: input.MobileNo,
			secondaryMobileNo: input.SecondaryMobileNo,
			email: existingEmployee.Email,
			panNo: panNo,
			adharNo: adharNo,
			address1: input.Address1,
			address2: input.Address2,
			address3: input.Address3,
			department: input.Department,
			designation: input.DesignationSpecified ? input.Designation : existingEmployee.Designation,
			dateOfJoining: input.DateOfJoining,
			employeeGroup: input.EmployeeGroup,
			qualification: input.QualificationSpecified ? input.Qualification : existingEmployee.Qualification,
			roleId: input.RoleId,
			identificationMark1: input.IdentificationMark1Specified ? input.IdentificationMark1 : existingEmployee.IdentificationMark1,
			city: input.City,
			state: input.State,
			country: input.Country,
			pinCode: input.Pincode,
			shiftId: existingEmployee.ShiftId
		);

		if (input.ProfilePicture is { } picture)
		{
			try
			{
				FileValidationService.ValidateProfilePictureUpload(picture.FileName, picture.Content);
			}
			catch (BusinessException)
			{
				const string message = "Choose a valid JPG, PNG, GIF or WebP photo within the size limit.";
				throw new Volo.Abp.Validation.AbpValidationException(message,
					[new System.ComponentModel.DataAnnotations.ValidationResult(message, ["ProfilePicture"])]);
			}
			await documents.ReplaceProfilePictureAsync(employee, picture.FileName, picture.Content);
		}

		employee = await employeeRepository.UpdateAsync(employee, autoSave: true);

		return await personalInfoProjection.ToPersonalInfoDtoAsync(await employeeRepository.GetAsync(employee.Id));
	}

	private static string ResolvePanNo(string? requestedPanNo, string existingPanNo) =>
		string.IsNullOrWhiteSpace(requestedPanNo)
			? existingPanNo
			: EmployeeIdentityUniquenessChecker.NormalizePan(requestedPanNo)!;

	private static string ResolveAdharNo(string? requestedAdharNo, string existingAdharNo) =>
		string.IsNullOrWhiteSpace(requestedAdharNo)
			? existingAdharNo
			: requestedAdharNo.Trim();

	private static void EnsureEmailUnchanged(string? existingEmail, string? requestedEmail)
	{
		if (string.Equals(existingEmail?.Trim(), requestedEmail?.Trim(), StringComparison.OrdinalIgnoreCase))
		{
			return;
		}

		throw new BusinessException(HRErrorCodes.EmployeeEmailCannotBeChanged)
			.WithData("field", nameof(UpdateEmployeePersonalInfoDto.Email));
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View)]
	public async Task<EmployeeDto> GetByUserIdAsync(Guid userId)
	{
		var employee = await employeeRepository.GetEmployeeByUserIdAsync(userId)
			?? throw new EntityNotFoundException(typeof(Employee), userId);

		await access.CheckEmployeeAccessAsync(employee.Id, requireOwnership: true);
		return await ProjectEmployeeAsync(employee);
	}

	private async Task<EmployeeDto> ProjectEmployeeAsync(Employee employee)
	{
		var dto = await personalInfoProjection.ToEmployeeDtoAsync(employee);
		dto.BankDetails = new BankDetailsDto();
		if (!await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit))
		{
			dto.PanNo = null;
			dto.AdharNo = null;
		}
		return dto;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View)]
	public async Task<EmployeeDto> GetWithDetailsAsync(Guid id)
	{
		await access.CheckEmployeeAccessAsync(id, requireOwnership: true);
		var employee = await employeeRepository.GetWithDetailsAsync(id)
			?? throw new EntityNotFoundException(typeof(Employee), id);

		var employeeDto = await ProjectEmployeeAsync(employee);

		var familyMembers = await familyMemberRepository.GetByEmployeeIdAsync(id);
		personalInfoProjection.PopulateFamilyDetails(employeeDto, familyMembers);

		return employeeDto;
	}

	[Authorize(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add)]
	[Authorize(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	public async Task<EmployeeDto> UpdateBankDetailsAsync(Guid employeeId, BankDetailsDto input)
	{
		await access.CheckEmployeeModifyAccessAsync(employeeId);
		var bankDetails = ObjectMapper.Map<BankDetailsDto, BankDetails>(input);
		var employee = await employeeManager.UpdateBankDetailsByEmployeeIdAsync(employeeId, bankDetails);
		employee = await employeeRepository.UpdateAsync(employee);
		return await ProjectEmployeeAsync(employee);
	}

}
