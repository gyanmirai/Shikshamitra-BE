using System;
using ShikshaMitra.Students.Records;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Students.Compliance;
using ShikshaMitra.Students.Enrollments.Registrations;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.AcademicSetups.Standards;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.StudentEnrollments.Registration;

public class StudentGeneralInfoAppService : StudentRegistrationBaseAppService,
	IStudentGeneralInfoAppService
{
	private readonly IStudentRepository studentRepository;
	private readonly IRepository<Standard, Guid> standardRepository;
	private readonly IRepository<Division, Guid> divisionRepository;
	private readonly EntityValidationService validationService;
	private readonly StudentScopeAccessService studentScopeAccessService;
	private readonly StudentIdentityComplianceAppService identityComplianceAppService;

	public StudentGeneralInfoAppService(
		IStudentRepository studentRepository,
		IRepository<Standard, Guid> standardRepository,
		IRepository<Division, Guid> divisionRepository,
		EntityValidationService validationService,
		StudentScopeAccessService studentScopeAccessService,
		StudentIdentityComplianceAppService identityComplianceAppService
	) : base(studentRepository, validationService, studentScopeAccessService)
	{
		this.studentRepository = studentRepository;
		this.standardRepository = standardRepository;
		this.divisionRepository = divisionRepository;
		this.validationService = validationService;
		this.studentScopeAccessService = studentScopeAccessService;
		this.identityComplianceAppService = identityComplianceAppService;
	}

	public async Task<StudentGeneralDetailsDto> GetRegistrationGeneralDetailsByIdAsync(Guid studentId)
		=> (await ReadAsync(studentId, null)).Details;
	internal Task<StudentRecordGeneralSection> GetRecordsSectionAsync(Guid studentId, StudentRecordSectionReadScope scope) => ReadAsync(studentId, scope);
	private async Task<StudentRecordGeneralSection> ReadAsync(Guid studentId, StudentRecordSectionReadScope? scope)
	{
		var student = await GetScopedRegistrationStudentAsync(
			studentId,
			nameof(GetRegistrationGeneralDetailsByIdAsync),
			StudentRegistrationErrorCodes.InvalidStatusForRegistrationView,
			includeStudentRecords: true);

		scope?.RequireContext(studentId, CurrentTenant.Id, CurrentUser.Id, CurrentUnitOfWork);
		var result = ObjectMapper.Map<Student, StudentGeneralDetailsDto>(student);
		await ApplyComplianceMaskAsync(student, result);

		return new(result, student.DivisionId, student.AdditionalDetail?.ProfilePictureUrl);
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<StudentGeneralDetailsDto> UpdateGeneralInfoAsync(Guid studentId, UpdateGeneralInfoDto input)
	{
		var student = await GetScopedRegistrationStudentAsync(
			studentId,
			nameof(UpdateGeneralInfoAsync),
			StudentRegistrationErrorCodes.InvalidStudentStatusForGeneralInfo,
			forProfileWrite: true);

		var operational = IsOperational(student);
		if (operational)
		{
			if ((input.AcademicMediumId.HasValue && input.AcademicMediumId != student.AcademicMediumId) ||
				(input.StandardId.HasValue && input.StandardId != student.StandardId) ||
				(input.DivisionId.HasValue && input.DivisionId != student.DivisionId))
				throw new BusinessException(StudentRegistrationErrorCodes.InvalidStudentStatusForGeneralInfo,
					"Use the Student Records placement workflow to change an enrolled student's placement.");
		}
		else await UpdateAcademicPlacementAsync(student, input);

		await studentScopeAccessService.EnsureCanUseInquiryPreferenceAsync(
			input.InquiryPreferenceId,
			student.AcademicYearId ?? throw new BusinessException(StudentRegistrationErrorCodes.InvalidStudentStatusForGeneralInfo),
			nameof(UpdateGeneralInfoAsync),
			student.AdditionalDetail?.InquiryPreferenceId);

		var panNo = StudentSensitiveValue.PreserveMasked(input.PanNo, student.AdditionalDetail?.PanNo);
		if (!operational)
		{
			panNo = await ResolveRegistrationPanAsync(student, input.PanNo);
			await identityComplianceAppService.CaptureRegistrationIdentityAsync(student, input.AadharNo, input.ApparId,
				input.PennNo, BuildStudentName(input.FirstName, input.MiddleName, input.LastName));
		}

		student.UpdateGeneralInformation(input.FirstName, input.MiddleName, input.LastName);

		student.AdditionalDetail?.UpdateGeneralInformation(
			input.DateOfBirth,
			input.Gender,
			input.ProfilePictureUrl,
			null,
			null,
			panNo,
			null,
			input.Religion,
			input.FamilyCast,
			input.CastCategory,
			input.Nationality,
			input.BirthPlace,
			input.MotherTongue,
			input.PreviousSchool,
			input.LastClassPassed,
			StudentRegistrationStateEnum.General,
			input.InquiryPreferenceId,
			input.FormNumber);

		student.ContactDetail?.UpdateContactInfo(
			input.PrimaryContactNo,
			input.SecondaryContactNo,
			input.Email,
			input.Address1,
			input.Address2,
			input.Address3,
			input.City,
			input.State,
			input.Country,
			input.Pincode);

		if (student.Status == StudentLifeCycleStatusEnum.RegistrationFormIssued)
		{
			student.ChangeStatus(StudentLifeCycleStatusEnum.Registration);
		}

		await studentRepository.UpdateAsync(student, autoSave: true);
		var result = ObjectMapper.Map<Student, StudentGeneralDetailsDto>(student);
		await ApplyComplianceMaskAsync(student, result);

		return result;
	}

	[UnitOfWork(isTransactional: true)]
	public async Task<StudentGeneralDetailsDto> CreateDirectRegistrationAsync(CreateDirectRegistrationDto createRegistrationDto)
	{
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Add);
		var academicMediumId = createRegistrationDto.AcademicMediumId;
		if (academicMediumId == Guid.Empty)
		{
			throw new BusinessException(StudentRegistrationErrorCodes.AcademicMediumNotFound, "Academic medium is required");
		}

		var standardId = createRegistrationDto.StandardId;
		if (standardId == Guid.Empty)
		{
			throw new BusinessException(StudentRegistrationErrorCodes.StandardNotFound, "Standard is required");
		}

		await validationService.ValidateAcademicMediumExistsAsync(academicMediumId);
		await validationService.ValidateStandardExistsAsync(standardId);

		var studentId = GuidGenerator.Create();

		var standard = await standardRepository.GetAsync(standardId, includeDetails: true)
			?? throw new BusinessException(StudentRegistrationErrorCodes.StandardNotFound, "Standard not found");

		if (standard.EducationMediumStage.EducationMedium.Id != academicMediumId)
		{
			throw new BusinessException(StudentRegistrationErrorCodes.StandardNotFound, "Standard does not belong to the specified Academic Medium");
		}

		await studentScopeAccessService.EnsureCanAccessPlacementAsync(
			standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId,
			standardId, createRegistrationDto.DivisionId, nameof(CreateDirectRegistrationAsync));
		if (createRegistrationDto.DivisionId.HasValue)
		{
			await EnsureDivisionMatchesStandardAsync(
				createRegistrationDto.DivisionId.Value,
				standardId,
				nameof(CreateDirectRegistrationAsync));
		}

		await studentScopeAccessService.EnsureCanUseInquiryPreferenceAsync(
			createRegistrationDto.InquiryPreferenceId,
			standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId,
			nameof(CreateDirectRegistrationAsync));

		var student = Student.CreateDirectRegistration(
			id: studentId,
			tenantId: CurrentTenant.Id,
			firstName: createRegistrationDto.FirstName,
			middleName: createRegistrationDto.MiddleName,
			lastName: createRegistrationDto.LastName,
			educationYearId: standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId,
			educationBoardId: standard.EducationMediumStage.EducationMedium.EducationBoardId,
			educationMediumId: academicMediumId,
			educationMediumStageId: standard.EducationMediumStageId,
			standardId: standardId,
			divisionId: createRegistrationDto.DivisionId,
			dateOfBirth: createRegistrationDto.DateOfBirth,
			gender: createRegistrationDto.Gender,
			primaryContactNo: createRegistrationDto.PrimaryContactNo,
			secondaryContactNo: createRegistrationDto.SecondaryContactNo,
			email: createRegistrationDto.Email,
			address1: createRegistrationDto.Address1,
			address2: createRegistrationDto.Address2,
			address3: createRegistrationDto.Address3,
			city: createRegistrationDto.City,
			state: createRegistrationDto.State,
			country: createRegistrationDto.Country,
			pincode: createRegistrationDto.Pincode);

		var panNo = await ResolveRegistrationPanAsync(student, createRegistrationDto.PanNo);
		student.AdditionalDetail?.UpdateGeneralInformation(
			createRegistrationDto.DateOfBirth,
			createRegistrationDto.Gender,
			createRegistrationDto.ProfilePictureUrl,
			null,
			null,
			panNo,
			null,
			createRegistrationDto.Religion,
			createRegistrationDto.FamilyCast,
			createRegistrationDto.CastCategory,
			createRegistrationDto.Nationality,
			createRegistrationDto.BirthPlace,
			createRegistrationDto.MotherTongue,
			createRegistrationDto.PreviousSchool,
			createRegistrationDto.LastClassPassed,
			StudentRegistrationStateEnum.General,
			createRegistrationDto.InquiryPreferenceId,
			createRegistrationDto.FormNumber);

		student.ChangeStatus(StudentLifeCycleStatusEnum.Registration);

		await studentRepository.InsertAsync(student, autoSave: true);
		await identityComplianceAppService.CaptureRegistrationIdentityAsync(student, createRegistrationDto.AadharNo,
			createRegistrationDto.ApparId, createRegistrationDto.PennNo,
			BuildStudentName(createRegistrationDto.FirstName, createRegistrationDto.MiddleName, createRegistrationDto.LastName));
		await CurrentUnitOfWork!.SaveChangesAsync();

		var result = ObjectMapper.Map<Student, StudentGeneralDetailsDto>(student);
		await ApplyComplianceMaskAsync(student, result);

		return result;
	}

	private async Task ApplyComplianceMaskAsync(Student student, StudentGeneralDetailsDto result)
	{
		if (!IsOperational(student) && !await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.IdentityCompliance.View))
		{
			// General registration access does not grant the separate identity-compliance read.
			result.AdharNo = null;
			result.ApparId = null;
			result.PanNo = null;
			return;
		}
		var compliance = await identityComplianceAppService.GetAsync(student.Id);
		ApplyComplianceMask(result, compliance);
	}

	private async Task<string?> ResolveRegistrationPanAsync(Student student, string? input)
	{
		var current = student.AdditionalDetail?.PanNo;
		if (string.IsNullOrWhiteSpace(input)) return current;
		if (StudentSensitiveValue.IsMasked(input)) return StudentSensitiveValue.PreserveMasked(input, current);
		if (await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.IdentityCompliance.ManageSensitive)) return input;
		if (await AuthorizationService.IsGrantedAsync(ShikshaMitraSubmodulePermissions.Students.IdentityCompliance.View) &&
			string.Equals(input.Trim(), current, StringComparison.OrdinalIgnoreCase)) return current;
		await AuthorizationService.CheckAsync(ShikshaMitraSubmodulePermissions.Students.IdentityCompliance.ManageSensitive);
		return input;
	}

	private static bool IsOperational(Student student) =>
		student.Status is StudentLifeCycleStatusEnum.Enrolled or StudentLifeCycleStatusEnum.InActive or StudentLifeCycleStatusEnum.Left;

	private async Task UpdateAcademicPlacementAsync(Student student, UpdateGeneralInfoDto input)
	{
		if (!input.AcademicMediumId.HasValue &&
		    !input.StandardId.HasValue &&
		    !input.DivisionId.HasValue)
		{
			return;
		}

		var academicMediumId = input.AcademicMediumId ?? student.AcademicMediumId;
		var standardId = input.StandardId ?? student.StandardId
			?? throw new BusinessException(StudentRegistrationErrorCodes.StandardNotFound, "Standard is required");

		await validationService.ValidateAcademicMediumExistsAsync(academicMediumId);
		await validationService.ValidateStandardExistsAsync(standardId);

		var standard = await standardRepository.GetAsync(standardId, includeDetails: true)
			?? throw new BusinessException(StudentRegistrationErrorCodes.StandardNotFound, "Standard not found");

		if (standard.EducationMediumStage.EducationMedium.Id != academicMediumId)
		{
			throw new BusinessException(StudentRegistrationErrorCodes.StandardNotFound, "Standard does not belong to the specified Academic Medium");
		}

		await studentScopeAccessService.EnsureCanAccessStandardAsync(standardId, nameof(UpdateGeneralInfoAsync));

		Guid? divisionId = input.DivisionId;
		if (divisionId.HasValue)
		{
			await EnsureDivisionMatchesStandardAsync(
				divisionId.Value,
				standardId,
				nameof(UpdateGeneralInfoAsync));
		}
		else if (student.StandardId == standardId)
		{
			divisionId = student.DivisionId;
		}

		await studentScopeAccessService.EnsureCanAccessPlacementAsync(
			standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId,
			standardId, divisionId, nameof(UpdateGeneralInfoAsync));
		student.UpdateAcademicPlacement(
			standard.EducationMediumStage.EducationMedium.EducationBoard.AcademicYearId,
			standard.EducationMediumStage.EducationMedium.EducationBoardId,
			academicMediumId,
			standard.EducationMediumStageId,
			standardId,
			divisionId);
	}

	private async Task EnsureDivisionMatchesStandardAsync(Guid divisionId, Guid standardId, string operation)
	{
		var division = await divisionRepository.GetAsync(divisionId);
		if (division.StandardId != standardId)
		{
			throw new BusinessException(StudentRegistrationErrorCodes.StandardNotFound, "Division does not belong to the selected Standard");
		}

		await studentScopeAccessService.EnsureCanAccessDivisionAsync(divisionId, operation);
	}

	private static void ApplyComplianceMask(StudentGeneralDetailsDto result, StudentIdentityComplianceDto compliance)
	{
		result.PanNo = StudentSensitiveValue.Mask(result.PanNo);
		result.AdharNo = compliance.AadhaarMasked;
		result.AadhaarMasked = compliance.AadhaarMasked;
		result.AadhaarVerificationStatus = compliance.AadhaarVerificationStatus;
		result.ApparId = compliance.ApaarId;
		result.ApaarConsentStatus = compliance.ApaarConsentStatus;
		result.ApaarVerificationStatus = compliance.ApaarVerificationStatus;
		result.PennNo = compliance.PenNumber;
		result.UdiseStudentCode = compliance.UdiseStudentCode;
		result.UdiseSyncStatus = compliance.UdiseSyncStatus;
		result.RteStatus = compliance.RteStatus;
		result.ScholarshipStatus = compliance.ScholarshipStatus;
	}

	private static string BuildStudentName(string firstName, string? middleName, string lastName) =>
		$"{firstName} {middleName} {lastName}".Replace("  ", " ").Trim();
}
