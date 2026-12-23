using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StaffTokenProvider = Microsoft.AspNetCore.Identity.DataProtectorTokenProvider<Volo.Abp.Identity.IdentityUser>;
using StaffTokenOptions = Microsoft.AspNetCore.Identity.DataProtectionTokenProviderOptions;
using StaffUserManager = Microsoft.AspNetCore.Identity.UserManager<Volo.Abp.Identity.IdentityUser>;
using ShikshaMitra.Common;
using ShikshaMitra.HR;
using ShikshaMitra.HR.Employees.FamilyInfo;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.TenantSettings;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Account;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Volo.Abp.Validation;
using Xunit;

namespace ShikshaMitra.HR.Employees;

public class EmployeePersonalInfoAppService_Tests : EmployeeWorkShiftTestBase
{
	private readonly IEmployeePersonalInfoAppService _personalInfoAppService;
	private readonly IEmployeeStatusAppService _employeeStatusAppService;
	private readonly EmployeePersonalInfoProjection _personalInfoProjection;
	private readonly IIdentityRoleRepository _roleRepository;
	private readonly IIdentityUserRepository _userRepository;
	private readonly IdentityUserManager _userManager;
	private readonly EmployeeManager _employeeManager;

	private readonly ICurrentTenant _currentTenant;
	private readonly IGuidGenerator _guidGenerator;
	private readonly IUnitOfWorkManager _unitOfWorkManager;

	public EmployeePersonalInfoAppService_Tests()
	{
		_personalInfoAppService = GetRequiredService<IEmployeePersonalInfoAppService>();
		_employeeStatusAppService = GetRequiredService<IEmployeeStatusAppService>();
		_personalInfoProjection = GetRequiredService<EmployeePersonalInfoProjection>();
		_roleRepository = GetRequiredService<IIdentityRoleRepository>();
		_userRepository = GetRequiredService<IIdentityUserRepository>();
		_userManager = GetRequiredService<IdentityUserManager>();
		_employeeManager = GetRequiredService<EmployeeManager>();

		_currentTenant = GetRequiredService<ICurrentTenant>();
		_guidGenerator = GetRequiredService<IGuidGenerator>();
		_unitOfWorkManager = GetRequiredService<IUnitOfWorkManager>();
	}

	[Fact]
	public async Task FamilyContact_Can_Be_Readded_After_Removal_While_Preserving_History()
	{
		await EnsureSchoolWideActorAsync();
		var employee = await _personalInfoAppService.CreateAsync(await BuildCreateDtoAsync());
		var family = GetRequiredService<IEmployeeFamilyInfoAppService>();
		var mother = new FamilyMemberInfo { Name = "Synthetic Mother" };
		var request = new FamilyInfoRequest
		{
			FatherDetails = new FamilyMemberInfo { Name = "Original Parent", Occupation = "Office Assistant" },
			MotherDetails = mother
		};
		await family.UpsertAsync(employee.Id, request);
		(await family.GetAsync(employee.Id)).FatherDetails!.Name.ShouldBe("Original Parent");

		await family.UpsertAsync(employee.Id, new FamilyInfoRequest { MotherDetails = mother });
		var removed = await family.GetAsync(employee.Id);
		removed.FatherDetails.ShouldBeNull();
		removed.MotherDetails!.Name.ShouldBe(mother.Name);

		request.FatherDetails = new FamilyMemberInfo { Name = "Readded Parent", Occupation = "Teacher" };
		await family.UpsertAsync(employee.Id, request);
		(await family.GetAsync(employee.Id)).FatherDetails!.Name.ShouldBe("Readded Parent");

		request.FatherDetails.Name = "Updated Parent";
		await family.UpsertAsync(employee.Id, request);
		var current = await family.GetAsync(employee.Id);
		current.FatherDetails!.Name.ShouldBe("Updated Parent");
		current.MotherDetails!.Name.ShouldBe(mother.Name);

		await WithUnitOfWorkAsync(async () =>
		{
			using var history = GetRequiredService<IDataFilter>().Disable<ISoftDelete>();
			var members = await GetRequiredService<IEmployeeFamilyMemberRepository>().GetByEmployeeIdAsync(employee.Id);
			var fathers = members.Where(member => member.RelationType == FamilyRelationType.Father).ToList();
			fathers.Count.ShouldBe(2);
			fathers.Single(member => member.IsDeleted).Name.ShouldBe("Original Parent");
			fathers.Single(member => !member.IsDeleted).Name.ShouldBe("Updated Parent");
		});
	}

	[Fact]
	public async Task CreateAsync_Should_Create_Employee_Without_ProfilePicture()
	{
		var input = await BuildCreateDtoAsync();

		var result = await _personalInfoAppService.CreateAsync(input);

		result.ShouldNotBeNull();
		result.Id.ShouldNotBe(Guid.Empty);
		result.FirstName.ShouldBe(input.FirstName);
		result.LastName.ShouldBe(input.LastName);
		result.PanNo.ShouldBe(input.PanNo);
		result.AdharNo.ShouldBe(input.AdharNo);
		result.EmployeeCode.ShouldNotBeNullOrEmpty();
		result.UserId.ShouldNotBeNull();
		result.UserId.Value.ShouldNotBe(Guid.Empty);
		result.ShiftId.ShouldBe(input.InitialWorkShiftAssignment!.WorkShiftId);
		result.Shift.ShouldNotBeNull();
		result.Shift!.Id.ShouldBe(input.InitialWorkShiftAssignment!.WorkShiftId);

		var linkedUser = await _userRepository.FindAsync(result.UserId.Value);
		linkedUser.ShouldNotBeNull();
		linkedUser!.Email.ShouldBe(input.Email);
	}

	[Fact]
	public async Task GetAsync_Should_Return_Selected_Shift_Details()
	{
		await EnsureSchoolWideActorAsync();
		var input = await BuildCreateDtoAsync($"shift.read.{Guid.NewGuid():N}@test.com");
		var created = await _personalInfoAppService.CreateAsync(input);

		var result = await _personalInfoAppService.GetAsync(created.Id);

		result.ShiftId.ShouldBe(input.InitialWorkShiftAssignment!.WorkShiftId);
		result.Shift.ShouldNotBeNull();
		result.Shift!.Id.ShouldBe(input.InitialWorkShiftAssignment!.WorkShiftId);
		result.Shift.ShiftName.ShouldNotBeNullOrWhiteSpace();
	}

	[Fact]
	public async Task Projection_Should_Resolve_Dated_Shift_When_Navigation_Is_Not_Loaded()
	{
		var roleId = await EnsureRoleExistsAsync();
		var shiftId = await EnsureShiftExistsAsync();
		var employee = new Employee(
			Guid.NewGuid(),
			_currentTenant.Id,
			null,
			$"DET-{Guid.NewGuid():N}"[..12],
			new EmployeeBasicInfo(
				ProfilePictureBlobName: null,
				LastName: "Employee",
				FirstName: "Detached",
				MiddleName: null,
				ShortName: null,
				EmployeeStatusType: EmployeeStatusType.Active,
				DateOfBirth: DateOnly.FromDateTime(new DateTime(1990, 5, 15)),
				FamilyCast: null,
				CastType: null,
				GenderType: GenderType.Male,
				Religion: null,
				MaritalStatus: null,
				BloodGroup: null,
				MobileNo: "9876543210",
				SecondaryMobileNo: null,
				Email: $"detached.shift.{Guid.NewGuid():N}@test.com",
				PanNo: UniquePan(),
				AdharNo: UniqueAdhar(),
				Address1: null,
				Address2: null,
				Address3: null,
				Department: null,
				Designation: null,
				DateOfJoining: DateOnly.FromDateTime(DateTime.UtcNow.Date),
				EmployeeGroup: null,
				Qualification: null,
				RoleId: roleId,
				IdentificationMark1: null,
				City: null,
				State: null,
				Country: null,
				PinCode: null,
				ShiftId: null),
			bankDetails: null,
			workExperiences: []);

		await GetRequiredService<IEmployeeRepository>().InsertAsync(employee, autoSave: true);
		await SetHistoricalWorkShiftAsync(employee.Id, shiftId, employee.DateOfJoining!.Value);
		var result = await _personalInfoProjection.ToPersonalInfoDtoAsync(employee);

		result.ShiftId.ShouldBe(shiftId);
		result.Shift.ShouldNotBeNull();
		result.Shift!.Id.ShouldBe(shiftId);
		result.Shift.ShiftName.ShouldNotBeNullOrWhiteSpace();
	}

	[Fact]
	public async Task Welcome_is_not_dispatched_if_the_outer_staff_creation_rolls_back()
	{
		var input = await BuildCreateDtoAsync($"rollback.{Guid.NewGuid():N}@example.invalid");
		var mail = GetRequiredService<FakeEmployeeEmailService>();
		using var transaction = GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await _personalInfoAppService.CreateAsync(input);
		await transaction.RollbackAsync();
		mail.Sent.ShouldNotContain(sent => sent.Email == input.Email);
	}

	[Fact]
		public async Task CreateAsync_Should_Create_Passwordless_Identity_And_Bound_Account_Setup()
	{
		var input = await BuildCreateDtoAsync($"login.credentials.{Guid.NewGuid():N}@test.com");

		var result = await _personalInfoAppService.CreateAsync(input);

		result.UserId.ShouldNotBeNull();
		var linkedUser = await _userRepository.GetAsync(result.UserId.Value);
		linkedUser.UserName.ShouldStartWith("test-");
		linkedUser.Email.ShouldBe(input.Email);
		linkedUser.EmailConfirmed.ShouldBeTrue();
		linkedUser.ShouldChangePasswordOnNextLogin.ShouldBeTrue();
		var welcome = GetRequiredService<FakeEmployeeEmailService>().Sent.Single(sent => sent.Email == input.Email);
		welcome.Username.ShouldBe(linkedUser.UserName);
		var legacyPassword = BuildLegacyPassword(input.Email!, input.MobileNo);
		(await _userManager.CheckPasswordAsync(linkedUser, legacyPassword)).ShouldBeFalse();

		(await _userManager.HasPasswordAsync(linkedUser)).ShouldBeFalse();
		var setup = GetRequiredService<FakeEmployeeEmailService>().GetSetup(linkedUser.UserName!);
		setup.UserId.ShouldBe(linkedUser.Id);
		setup.TenantId.ShouldBe(linkedUser.TenantId);
		string.IsNullOrWhiteSpace(setup.ResetToken).ShouldBeFalse();
		// Exercise expiry with the same protection scope, without waiting or changing shared token policy.
		var protection = GetRequiredService<IDataProtectionProvider>();
		var configured = GetRequiredService<IOptions<StaffTokenOptions>>().Value;
		configured.TokenLifespan.ShouldBeInRange(TimeSpan.FromSeconds(1), TimeSpan.FromDays(1));
		var expired = new StaffTokenProvider(protection, Options.Create(new StaffTokenOptions
		{
			Name = configured.Name,
			TokenLifespan = TimeSpan.Zero
		}), NullLogger<StaffTokenProvider>.Instance);
		(await WithUnitOfWorkAsync(async () => await _userManager.VerifyUserTokenAsync(
			await _userManager.GetByIdAsync(linkedUser.Id), _userManager.Options.Tokens.PasswordResetTokenProvider,
			StaffUserManager.ResetPasswordTokenPurpose, setup.ResetToken))).ShouldBeTrue();
		(await expired.ValidateAsync(StaffUserManager.ResetPasswordTokenPurpose, setup.ResetToken, _userManager,
			linkedUser)).ShouldBeFalse();
	}

	[Fact]
	public async Task CreateAsync_Should_Use_Distinct_Logins_For_Duplicate_Employee_Names()
	{
		var firstInput = await BuildCreateDtoAsync($"login.duplicate.first.{Guid.NewGuid():N}@test.com");
		firstInput.FirstName = "Collision";
		firstInput.LastName = "Login";
		firstInput.MobileNo = "9876543211";
		var first = await _personalInfoAppService.CreateAsync(firstInput);

		var secondInput = await BuildCreateDtoAsync($"login.duplicate.second.{Guid.NewGuid():N}@test.com");
		secondInput.FirstName = firstInput.FirstName;
		secondInput.LastName = firstInput.LastName;
		secondInput.MobileNo = "9876543212";

		var result = await _personalInfoAppService.CreateAsync(secondInput);

		result.UserId.ShouldNotBeNull();
		var linkedUser = await _userRepository.GetAsync(result.UserId.Value);
		var firstUser = await _userRepository.GetAsync(first.UserId!.Value);
		firstUser.UserName.ShouldStartWith("collisio-");
		linkedUser.UserName.ShouldStartWith("collisio-");
		linkedUser.UserName.ShouldNotBe(firstUser.UserName);
		linkedUser.Email.ShouldBe(secondInput.Email);
		linkedUser.ShouldChangePasswordOnNextLogin.ShouldBeTrue();

		var welcome = GetRequiredService<FakeEmployeeEmailService>();
		var setup = welcome.GetSetup(linkedUser.UserName!);
		var firstSetup = welcome.GetSetup(firstUser.UserName!);
		(setup.ResetToken == firstSetup.ResetToken).ShouldBeFalse();
		(await _userManager.VerifyUserTokenAsync(firstUser, _userManager.Options.Tokens.PasswordResetTokenProvider,
			StaffUserManager.ResetPasswordTokenPurpose, setup.ResetToken)).ShouldBeFalse();
	}

	[Fact]
	public async Task FirstLogin_Should_Clear_Password_Change_Requirement_After_Owner_Reset()
	{
		var input = await BuildCreateDtoAsync($"first.login.{Guid.NewGuid():N}@example.invalid");
		var created = await _personalInfoAppService.CreateAsync(input);
		created.UserId.ShouldNotBeNull();
		var userId = created.UserId.Value;
		var user = await _userRepository.GetAsync(userId);
		user.ShouldChangePasswordOnNextLogin.ShouldBeTrue();
		(await _userManager.HasPasswordAsync(user)).ShouldBeFalse();
		var resetToken = GetRequiredService<FakeEmployeeEmailService>().GetSetup(user.UserName!).ResetToken;
		const string newPassword = "Local-Staff-Reset-29!";
		await GetRequiredService<IAccountAppService>().ResetPasswordAsync(new ResetPasswordDto
		{
			UserId = userId,
			ResetToken = resetToken,
			Password = newPassword
		});

		var updated = await WithUnitOfWorkAsync(() => _userManager.GetByIdAsync(userId));
		updated.ShouldChangePasswordOnNextLogin.ShouldBeFalse();
		(await _userManager.CheckPasswordAsync(updated, newPassword)).ShouldBeTrue();
		(await _userManager.VerifyUserTokenAsync(updated, _userManager.Options.Tokens.PasswordResetTokenProvider,
			StaffUserManager.ResetPasswordTokenPurpose, resetToken)).ShouldBeFalse();
	}

	[Fact]
	public async Task CreateWithProfilePictureAsync_Should_Create_Employee_With_Picture()
	{
		await EnsureSchoolWideActorAsync();
		var input = await BuildCreateDtoAsync("pic.employee@test.com");
		var pngBytes = BuildMinimalPng();

		var result = await _personalInfoAppService.CreateWithProfilePictureAsync(
			input, "avatar.png", pngBytes);

		result.ShouldNotBeNull();
		result.Id.ShouldNotBe(Guid.Empty);
		result.FirstName.ShouldBe(input.FirstName);

		var reloaded = await _personalInfoAppService.GetAsync(result.Id);
		reloaded.ShouldNotBeNull();
		reloaded.EmployeeCode.ShouldBe(result.EmployeeCode);
	}

	[Fact]
	public async Task CreateWithProfilePictureAsync_Should_Reject_Invalid_Extension()
	{
		var input = await BuildCreateDtoAsync("bad.ext@test.com");
		var pngBytes = BuildMinimalPng();

		await Should.ThrowAsync<Volo.Abp.BusinessException>(async () =>
		{
			await _personalInfoAppService.CreateWithProfilePictureAsync(
				input, "avatar.bmp", pngBytes);
		});
	}

	[Fact]
	public async Task CreateAsync_Should_Assign_Identity_User_To_Selected_Role()
	{
		var input = await BuildCreateDtoAsync($"role.assign.{Guid.NewGuid():N}@test.com");

		var result = await _personalInfoAppService.CreateAsync(input);

		result.UserId.ShouldNotBeNull();
		var user = await _userRepository.GetAsync(result.UserId.Value);
		var role = await _roleRepository.GetAsync(input.RoleId);

		(role.Name is not null).ShouldBeTrue();
		var inRole = await _userManager.IsInRoleAsync(user, role.Name!);
		inRole.ShouldBeTrue();
	}

	[Theory]
	[InlineData("Student")]
	[InlineData("Parent")]
	[InlineData(" parent ")]
	public async Task CreateAsync_Should_Reject_Reserved_NonEmployee_Roles(string roleName)
	{
		var normalizedRoleName = roleName.Trim();
		var existingRole = (await _roleRepository.GetListAsync()).FirstOrDefault(role =>
			string.Equals(role.Name?.Trim(), normalizedRoleName, StringComparison.OrdinalIgnoreCase));
		var roleId = existingRole?.Id ?? _guidGenerator.Create();
		if (existingRole == null)
		{
			await _roleRepository.InsertAsync(
				new IdentityRole(roleId, roleName, _currentTenant.Id),
				autoSave: true);
		}

		var input = await BuildCreateDtoAsync($"role.reserved.{Guid.NewGuid():N}@test.com");
		input.RoleId = roleId;

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
			_personalInfoAppService.CreateAsync(input));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeRoleNotAllowed);
		exception.Message.ShouldContain("Staff audience");
	}

	[Fact]
	public async Task CreateAsync_Should_Reject_Renamed_NonEmployee_Role_By_Audience()
	{
		var role = new IdentityRole(
			_guidGenerator.Create(),
			$"Learner Support {Guid.NewGuid():N}",
			_currentTenant.Id);
		role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Student);
		await _roleRepository.InsertAsync(role, autoSave: true);

		var input = await BuildCreateDtoAsync($"role.audience.{Guid.NewGuid():N}@test.com");
		input.RoleId = role.Id;

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
			_personalInfoAppService.CreateAsync(input));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeRoleNotAllowed);
		exception.Data["roleAudience"].ShouldBe(EmployeeRoleAudience.Student);
	}

	[Fact]
	public async Task CreateAsync_Should_Reject_Employee_Role_Without_Explicit_Onboarding_Approval()
	{
		var role = new IdentityRole(
			_guidGenerator.Create(),
			$"Unapproved Employee Role {Guid.NewGuid():N}",
			_currentTenant.Id);
		role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
		role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.Both);
		await _roleRepository.InsertAsync(role, autoSave: true);
		var input = await BuildCreateDtoAsync($"role.unapproved.{Guid.NewGuid():N}@test.com");
		input.RoleId = role.Id;

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
			_personalInfoAppService.CreateAsync(input));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeRoleAssignmentNotAllowed);
		exception.Data["roleId"].ShouldBe(role.Id);
	}

	[Fact]
	public async Task CreateAsync_Should_Reject_Approved_Role_Without_Explicit_Employee_Audience()
	{
		var role = new IdentityRole(
			_guidGenerator.Create(),
			$"Missing Audience Role {Guid.NewGuid():N}",
			_currentTenant.Id);
		role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.Both);
		role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
		await _roleRepository.InsertAsync(role, autoSave: true);
		var input = await BuildCreateDtoAsync($"role.missing.audience.{Guid.NewGuid():N}@test.com");
		input.RoleId = role.Id;

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
			_personalInfoAppService.CreateAsync(input));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeRoleNotAllowed);
	}

	[Theory]
	[InlineData("admin")]
	[InlineData("super-admin")]
	public async Task CreateAsync_Should_Reject_Reserved_System_Role_Even_With_Stale_Approval(
		string roleName)
	{
		var role = (await _roleRepository.GetListAsync()).FirstOrDefault(role =>
			string.Equals(role.Name, roleName, StringComparison.OrdinalIgnoreCase));
		var isNewRole = role == null;
		role ??= new IdentityRole(_guidGenerator.Create(), roleName, _currentTenant.Id);
		role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
		role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.NonTeaching);
		role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
		if (isNewRole)
		{
			await _roleRepository.InsertAsync(role, autoSave: true);
		}
		else
		{
			await _roleRepository.UpdateAsync(role, autoSave: true);
		}
		var input = await BuildCreateDtoAsync($"role.reserved.system.{Guid.NewGuid():N}@test.com");
		input.RoleId = role.Id;

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
			_personalInfoAppService.CreateAsync(input));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeRoleAssignmentNotAllowed);
	}

	[Fact]
	public async Task CreateAsync_Should_Reject_Missing_Employee_Group()
	{
		var input = await BuildCreateDtoAsync($"role.group.required.{Guid.NewGuid():N}@test.com");
		input.EmployeeGroup = null;

		var exception = await Should.ThrowAsync<AbpValidationException>(() =>
			_personalInfoAppService.CreateAsync(input));

		exception.ValidationErrors.ShouldContain(error =>
			error.MemberNames.Contains(nameof(CreateEmployeePersonalInfoDto.EmployeeGroup)) &&
			error.ErrorMessage != null &&
			error.ErrorMessage.Contains(
				"Staff group is required.",
				StringComparison.Ordinal));
	}

	[Fact]
	public async Task Employee_Manager_Should_Reject_Missing_Employee_Group_When_Validation_Is_Bypassed()
	{
		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
			_employeeManager.CreateEmployeeAsync(
				userId: Guid.NewGuid(),
				roleId: Guid.NewGuid(),
				firstName: "Missing",
				lastName: "Group",
				middleName: null,
				shortName: "MG",
				employeeStatusType: EmployeeStatusType.Active,
				dateOfBirth: new DateOnly(1990, 1, 1)));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeGroupRequired);
		exception.Message.ShouldBe("Staff group is required.");
	}

	[Fact]
	public void Basic_Info_Create_Contract_Should_Reject_Missing_Employee_Group()
	{
		var validator = new CreateEmployeeBasicInfoDtoValidator(GetRequiredService<IClock>());

		var result = validator.Validate(new CreateEmployeeBasicInfoDto());

		result.Errors.ShouldContain(error =>
			error.PropertyName == nameof(CreateEmployeeBasicInfoDto.EmployeeGroup) &&
			error.ErrorMessage == "Staff group is required.");
	}

	[Fact]
	public async Task CreateAsync_Should_Reject_Role_For_A_Different_Employee_Group()
	{
		var teachingRole = await CreateEmployeeRoleAsync(EmployeeGroupAudience.Teaching);
		var input = await BuildCreateDtoAsync($"role.group.create.{Guid.NewGuid():N}@test.com");
		input.RoleId = teachingRole.Id;
		input.EmployeeGroup = EmployeeGroupType.NonTeaching;

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
			_personalInfoAppService.CreateAsync(input));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeRoleGroupNotAllowed);
		exception.Data["employeeGroup"].ShouldBe(EmployeeGroupType.NonTeaching);
		exception.Data["employeeGroupAudience"].ShouldBe(EmployeeGroupAudience.Teaching);
	}

	[Theory]
	[InlineData(false, null)]
	[InlineData(true, null)]
	[InlineData(true, "")]
	[InlineData(true, "Revised value")]
	public async Task UpdateAsync_Should_Preserve_Only_Unspecified_Supplementary_Fields(bool specified, string? value)
	{
		await EnsureSchoolWideActorAsync();
		var input = await BuildCreateDtoAsync($"supplementary.{Guid.NewGuid():N}@test.com");
		input.Designation = "Senior Teacher";
		input.Qualification = "M.Ed.";
		input.IdentificationMark1 = "Mole on left cheek";
		var created = await _personalInfoAppService.CreateAsync(input);
		var update = new UpdateEmployeePersonalInfoDto
		{
			FirstName = created.FirstName,
			LastName = "RevisedSurname",
			MobileNo = created.MobileNo,
			Email = created.Email,
			DateOfBirth = created.DateOfBirth,
			GenderType = created.GenderType,
			DateOfJoining = created.DateOfJoining,
			EmployeeGroup = created.EmployeeGroup,
			RoleId = created.RoleId
		};
		if (specified)
		{
			update.Designation = value;
			update.Qualification = value;
			update.IdentificationMark1 = value;
		}

		await _personalInfoAppService.UpdateAsync(created.Id, update);
		var saved = await _personalInfoAppService.GetAsync(created.Id);

		saved.LastName.ShouldBe("RevisedSurname");
		saved.Designation.ShouldBe(specified ? value : input.Designation);
		saved.Qualification.ShouldBe(specified ? value : input.Qualification);
		saved.IdentificationMark1.ShouldBe(specified ? value : input.IdentificationMark1);
	}

	[Fact]
	public async Task UpdateAsync_Should_Update_Basic_Info_Without_Activating_Employee()
	{
		await EnsureSchoolWideActorAsync();
		var created = await _personalInfoAppService.CreateAsync(
			await BuildCreateDtoAsync($"basic.update.{Guid.NewGuid():N}@test.com"));

		var result = await _personalInfoAppService.UpdateAsync(created.Id, new UpdateEmployeePersonalInfoDto
		{
			FirstName = created.FirstName,
			LastName = created.LastName,
			MobileNo = created.MobileNo,
			Email = created.Email,
			PanNo = created.PanNo,
			AdharNo = created.AdharNo,
			DateOfBirth = created.DateOfBirth,
			GenderType = created.GenderType,
			DateOfJoining = created.DateOfJoining,
			EmployeeStatusType = EmployeeStatusType.Active,
			RoleId = created.RoleId,
			ShiftId = created.ShiftId
		});

		result.Email.ShouldBe(created.Email);
		result.PanNo.ShouldBe(created.PanNo);
		result.AdharNo.ShouldBe(created.AdharNo);
		result.EmployeeStatusType.ShouldBe(EmployeeStatusType.Inactive);
		result.EmployeeGroup.ShouldBe(created.EmployeeGroup);
	}

	[Fact]
	public async Task UpdateAsync_Should_Reject_Reserved_Role_Before_Removing_Current_Role()
	{
		await EnsureSchoolWideActorAsync();
		var created = await _personalInfoAppService.CreateAsync(
			await BuildCreateDtoAsync($"role.update.reserved.{Guid.NewGuid():N}@test.com"));
		var parentRole = (await _roleRepository.GetListAsync()).FirstOrDefault(role =>
			string.Equals(role.Name?.Trim(), "Parent", StringComparison.OrdinalIgnoreCase));
		if (parentRole == null)
		{
			parentRole = await _roleRepository.InsertAsync(
				new IdentityRole(_guidGenerator.Create(), "Parent", _currentTenant.Id),
				autoSave: true);
		}

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
			_personalInfoAppService.UpdateAsync(created.Id, new UpdateEmployeePersonalInfoDto
			{
				FirstName = created.FirstName,
				LastName = created.LastName,
				MobileNo = created.MobileNo,
				Email = created.Email,
				PanNo = created.PanNo,
				AdharNo = created.AdharNo,
				DateOfBirth = created.DateOfBirth,
				GenderType = created.GenderType,
				DateOfJoining = created.DateOfJoining,
				EmployeeStatusType = EmployeeStatusType.Active,
				RoleId = parentRole.Id,
				ShiftId = created.ShiftId
			}));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeRoleNotAllowed);
		var user = await _userRepository.GetAsync(created.UserId!.Value);
		var originalRole = await _roleRepository.GetAsync(created.RoleId);
		(await _userManager.IsInRoleAsync(user, originalRole.Name!)).ShouldBeTrue();
	}

	[Fact]
	public async Task UpdateAsync_Should_Reject_A_Group_Incompatible_Role_Before_Removing_Current_Role()
	{
		await EnsureSchoolWideActorAsync();
		var currentRole = await CreateEmployeeRoleAsync(EmployeeGroupAudience.Teaching);
		var input = await BuildCreateDtoAsync($"role.group.swap.{Guid.NewGuid():N}@test.com");
		input.RoleId = currentRole.Id;
		input.EmployeeGroup = EmployeeGroupType.Teaching;
		var created = await _personalInfoAppService.CreateAsync(input);
		var nonTeachingRole = await CreateEmployeeRoleAsync(EmployeeGroupAudience.NonTeaching);

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
			_personalInfoAppService.UpdateAsync(created.Id, new UpdateEmployeePersonalInfoDto
			{
				FirstName = created.FirstName,
				LastName = created.LastName,
				MobileNo = created.MobileNo,
				Email = created.Email,
				PanNo = created.PanNo,
				AdharNo = created.AdharNo,
				DateOfBirth = created.DateOfBirth,
				GenderType = created.GenderType,
				DateOfJoining = created.DateOfJoining,
				EmployeeGroup = EmployeeGroupType.Teaching,
				EmployeeStatusType = EmployeeStatusType.Active,
				RoleId = nonTeachingRole.Id,
				ShiftId = created.ShiftId
			}));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeRoleGroupNotAllowed);
		var user = await _userRepository.GetAsync(created.UserId!.Value);
		(await _userManager.IsInRoleAsync(user, currentRole.Name!)).ShouldBeTrue();
	}

	[Fact]
	public async Task UpdateAsync_Should_Preserve_An_Unchanged_Legacy_Custom_Role()
	{
		await EnsureSchoolWideActorAsync();
		var legacyRole = await CreateEmployeeRoleAsync(EmployeeGroupAudience.Both);
		var input = await BuildCreateDtoAsync($"role.legacy.retention.{Guid.NewGuid():N}@test.com");
		input.RoleId = legacyRole.Id;
		var created = await _personalInfoAppService.CreateAsync(input);
		using (var metadataUow = _unitOfWorkManager.Begin(requiresNew: true))
		{
			var persistedLegacyRole = await _roleRepository.GetAsync(legacyRole.Id);
			persistedLegacyRole.ExtraProperties.Remove(EmployeeRoleAudience.ExtraPropertyName);
			persistedLegacyRole.ExtraProperties.Remove(
				EmployeeOnboardingRoleAssignment.ExtraPropertyName);
			await _roleRepository.UpdateAsync(persistedLegacyRole, autoSave: true);
			await metadataUow.CompleteAsync();
		}

		EmployeePersonalInfoDto updated;
		using (var updateUow = _unitOfWorkManager.Begin(requiresNew: true))
		{
			updated = await _personalInfoAppService.UpdateAsync(
				created.Id,
				new UpdateEmployeePersonalInfoDto
				{
					FirstName = "Legacy",
					LastName = created.LastName,
					MobileNo = created.MobileNo,
					Email = created.Email,
					PanNo = created.PanNo,
					AdharNo = created.AdharNo,
					DateOfBirth = created.DateOfBirth,
					GenderType = created.GenderType,
					DateOfJoining = created.DateOfJoining,
					EmployeeGroup = created.EmployeeGroup,
					EmployeeStatusType = EmployeeStatusType.Active,
					RoleId = legacyRole.Id,
					ShiftId = created.ShiftId
				});
			await updateUow.CompleteAsync();
		}

		updated.FirstName.ShouldBe("Legacy");
		updated.RoleId.ShouldBe(legacyRole.Id);
	}

	[Fact]
	public async Task UpdateAsync_Should_Reject_Group_Change_When_The_Current_Role_Is_Incompatible()
	{
		await EnsureSchoolWideActorAsync();
		var teachingRole = await CreateEmployeeRoleAsync(EmployeeGroupAudience.Teaching);
		var input = await BuildCreateDtoAsync($"role.group.update.{Guid.NewGuid():N}@test.com");
		input.RoleId = teachingRole.Id;
		input.EmployeeGroup = EmployeeGroupType.Teaching;
		var created = await _personalInfoAppService.CreateAsync(input);

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
			_personalInfoAppService.UpdateAsync(created.Id, new UpdateEmployeePersonalInfoDto
			{
				FirstName = created.FirstName,
				LastName = created.LastName,
				MobileNo = created.MobileNo,
				Email = created.Email,
				PanNo = created.PanNo,
				AdharNo = created.AdharNo,
				DateOfBirth = created.DateOfBirth,
				GenderType = created.GenderType,
				DateOfJoining = created.DateOfJoining,
				EmployeeGroup = EmployeeGroupType.NonTeaching,
				EmployeeStatusType = EmployeeStatusType.Active,
				RoleId = teachingRole.Id,
				ShiftId = created.ShiftId
			}));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeRoleGroupNotAllowed);
		var unchanged = await _personalInfoAppService.GetAsync(created.Id);
		unchanged.EmployeeGroup.ShouldBe(EmployeeGroupType.Teaching);
	}

	[Fact]
	public async Task UpdateAsync_Should_Reject_Email_Change()
	{
		await EnsureSchoolWideActorAsync();
		var created = await _personalInfoAppService.CreateAsync(
			await BuildCreateDtoAsync($"email.immutable.{Guid.NewGuid():N}@test.com"));

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
			_personalInfoAppService.UpdateAsync(created.Id, new UpdateEmployeePersonalInfoDto
			{
				FirstName = created.FirstName,
				LastName = created.LastName,
				MobileNo = created.MobileNo,
				Email = $"changed.{Guid.NewGuid():N}@test.com",
				PanNo = created.PanNo,
				AdharNo = created.AdharNo,
				DateOfBirth = created.DateOfBirth,
				GenderType = created.GenderType,
				DateOfJoining = created.DateOfJoining,
				EmployeeStatusType = EmployeeStatusType.Active,
				RoleId = created.RoleId,
				ShiftId = created.ShiftId
			}));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeEmailCannotBeChanged);
		exception.Data["field"].ShouldBe(nameof(UpdateEmployeePersonalInfoDto.Email));
		exception.Data.Contains("existingEmail").ShouldBeFalse();
		exception.Data.Contains("requestedEmail").ShouldBeFalse();
	}

	[Fact]
	public async Task UpdateAsync_Should_Update_Pan_And_Adhar()
	{
		await EnsureSchoolWideActorAsync();
		var created = await _personalInfoAppService.CreateAsync(
			await BuildCreateDtoAsync($"identity.update.{Guid.NewGuid():N}@test.com"));
		var panNo = UniquePan();
		var adharNo = UniqueAdhar();

		var result = await _personalInfoAppService.UpdateAsync(created.Id, new UpdateEmployeePersonalInfoDto
		{
			FirstName = created.FirstName,
			LastName = created.LastName,
			MobileNo = created.MobileNo,
			Email = created.Email,
			PanNo = panNo,
			AdharNo = adharNo,
			DateOfBirth = created.DateOfBirth,
			GenderType = created.GenderType,
			DateOfJoining = created.DateOfJoining,
			EmployeeStatusType = EmployeeStatusType.Active,
			RoleId = created.RoleId,
			ShiftId = created.ShiftId
		});

		result.PanNo.ShouldBe(panNo);
		result.AdharNo.ShouldBe(adharNo);
	}

	[Fact]
	public async Task CreateAsync_Should_Reject_Duplicate_Pan()
	{
		var first = await BuildCreateDtoAsync($"duplicate.pan.1.{Guid.NewGuid():N}@test.com");
		await _personalInfoAppService.CreateAsync(first);
		var second = await BuildCreateDtoAsync($"duplicate.pan.2.{Guid.NewGuid():N}@test.com");
		second.PanNo = first.PanNo;

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(async () =>
			await _personalInfoAppService.CreateAsync(second));

		exception.Code.ShouldBe(HRErrorCodes.EmployeePanAlreadyExists);
	}

	[Fact]
	public async Task CreateAsync_Should_Reject_Duplicate_Adhar()
	{
		var first = await BuildCreateDtoAsync($"duplicate.adhar.1.{Guid.NewGuid():N}@test.com");
		await _personalInfoAppService.CreateAsync(first);
		var second = await BuildCreateDtoAsync($"duplicate.adhar.2.{Guid.NewGuid():N}@test.com");
		second.AdharNo = first.AdharNo;

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(async () =>
			await _personalInfoAppService.CreateAsync(second));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeAdharAlreadyExists);
	}

	[Fact]
	public async Task CreateAsync_Should_Reject_Nonexistent_ShiftId()
	{
		var input = await BuildCreateDtoAsync($"missing.shift.create.{Guid.NewGuid():N}@test.com");
		input.InitialWorkShiftAssignment!.WorkShiftId = Guid.NewGuid();

		var exception = await Should.ThrowAsync<Volo.Abp.BusinessException>(async () =>
			await _personalInfoAppService.CreateAsync(input));

		exception.Code.ShouldBe(HRErrorCodes.WorkShiftInvalid);
	}

	[Fact]
	public async Task UpdateAsync_Should_Preserve_Employee_Work_Shift()
	{
		await EnsureSchoolWideActorAsync();
		var created = await _personalInfoAppService.CreateAsync(
			await BuildCreateDtoAsync($"missing.shift.update.{Guid.NewGuid():N}@test.com"));

		var result = await _personalInfoAppService.UpdateAsync(created.Id, new UpdateEmployeePersonalInfoDto
			{
				FirstName = created.FirstName,
				LastName = created.LastName,
				MobileNo = created.MobileNo,
				Email = created.Email,
				PanNo = created.PanNo,
				AdharNo = created.AdharNo,
				DateOfBirth = created.DateOfBirth,
				GenderType = created.GenderType,
				DateOfJoining = created.DateOfJoining,
				EmployeeStatusType = EmployeeStatusType.Active,
				RoleId = created.RoleId,
				ShiftId = Guid.NewGuid()
			});

		result.ShiftId.ShouldBe(created.ShiftId);
	}

	[Fact]
	public async Task UpdateAsync_Should_Preserve_Existing_Inactive_Status()
	{
		await EnsureSchoolWideActorAsync();
		var created = await _personalInfoAppService.CreateAsync(
			await BuildCreateDtoAsync($"inactive.update.{Guid.NewGuid():N}@test.com"));
		await _employeeStatusAppService.ChangeStatusAsync(created.Id, new ChangeEmployeeStatusDto
		{
			EmployeeStatusType = EmployeeStatusType.Inactive,
			Remarks = "Temporarily inactive",
			EffectiveDate = DateOnly.FromDateTime(DateTime.UtcNow)
		});

		var result = await _personalInfoAppService.UpdateAsync(created.Id, new UpdateEmployeePersonalInfoDto
		{
			FirstName = "Updated",
			LastName = created.LastName,
			MobileNo = created.MobileNo,
			Email = created.Email,
			PanNo = created.PanNo,
			AdharNo = created.AdharNo,
			DateOfBirth = created.DateOfBirth,
			GenderType = created.GenderType,
			DateOfJoining = created.DateOfJoining,
			EmployeeStatusType = EmployeeStatusType.Active,
			RoleId = created.RoleId,
			ShiftId = created.ShiftId
		});

		result.FirstName.ShouldBe("Updated");
		result.EmployeeStatusType.ShouldBe(EmployeeStatusType.Inactive);
	}

	#region Helpers

	private async Task<CreateEmployeePersonalInfoDto> BuildCreateDtoAsync(string? email = null)
	{
		var roleId = await EnsureRoleExistsAsync();
		var shiftId = await EnsureShiftExistsAsync();
		return new CreateEmployeePersonalInfoDto
		{
			FirstName = "Test",
			LastName = "Employee",
			MobileNo = "9876543210",
			Email = email ?? $"test.emp.{Guid.NewGuid():N}@test.com",
			PanNo = UniquePan(),
			AdharNo = UniqueAdhar(),
			DateOfBirth = DateOnly.FromDateTime(new DateTime(1990, 5, 15)),
			GenderType = GenderType.Male,
			CastType = CastType.General,
			FamilyCaste = "General",
			DateOfJoining = DateOnly.FromDateTime(DateTime.UtcNow.Date),
			EmployeeStatusType = EmployeeStatusType.Active,
			EmployeeGroup = EmployeeGroupType.NonTeaching,
			RoleId = roleId,
			InitialWorkShiftAssignment = await InitialWorkShiftAsync(shiftId)
		};
	}

	private static string BuildLegacyPassword(string username, string mobileNo)
	{
		var last4Digits = mobileNo[^4..];
		var capitalizedUsername = char.ToUpper(username[0]) + username[1..];
		return $"{capitalizedUsername}@{last4Digits}";
	}

	private async Task<Guid> EnsureRoleExistsAsync()
	{
		var roles = await _roleRepository.GetListAsync();
		var existing = roles.FirstOrDefault(role =>
			string.Equals(
				role.GetProperty<string>(EmployeeRoleAudience.ExtraPropertyName),
				EmployeeRoleAudience.Employee,
				StringComparison.Ordinal) &&
			role.GetProperty<bool>(EmployeeOnboardingRoleAssignment.ExtraPropertyName) &&
			string.Equals(
				EmployeeGroupAudience.ResolveOrDefault(
					role.GetProperty<string>(EmployeeGroupAudience.ExtraPropertyName)),
				EmployeeGroupAudience.Both,
				StringComparison.Ordinal));
		if (existing != null) return existing.Id;

		var id = _guidGenerator.Create();
		var role = new IdentityRole(id, $"TestRole-{id:N}", _currentTenant.Id);
		role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
		role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, EmployeeGroupAudience.Both);
		role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
		await _roleRepository.InsertAsync(role, autoSave: true);
		return id;
	}

	private async Task<IdentityRole> CreateEmployeeRoleAsync(string employeeGroupAudience)
	{
		var role = new IdentityRole(
			_guidGenerator.Create(),
			$"Employee Role {Guid.NewGuid():N}",
			_currentTenant.Id);
		role.SetProperty(EmployeeRoleAudience.ExtraPropertyName, EmployeeRoleAudience.Employee);
		role.SetProperty(EmployeeGroupAudience.ExtraPropertyName, employeeGroupAudience);
		role.SetProperty(EmployeeOnboardingRoleAssignment.ExtraPropertyName, true);
		return await _roleRepository.InsertAsync(role, autoSave: true);
	}

	private Task<Guid> EnsureShiftExistsAsync() =>
		EnsureWorkShiftAsync("EmployeePersonalInfoAppService shift", new TimeOnly(8, 0), new TimeOnly(16, 0));

	private static byte[] BuildMinimalPng()
	{
		return
		[
			0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
			0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
			0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
			0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
			0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
			0x54, 0x78, 0x9C, 0x62, 0x00, 0x00, 0x00, 0x02,
			0x00, 0x01, 0xE5, 0x27, 0xDE, 0xFC, 0x00, 0x00,
			0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42,
			0x60, 0x82
		];
	}

	#endregion
}
