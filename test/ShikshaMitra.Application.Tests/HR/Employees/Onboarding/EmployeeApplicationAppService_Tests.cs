using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using Volo.Abp.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees.PersonalInfo;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.HR.Payroll.Compensation;
using ShikshaMitra.HR.Payroll.Templates;
using ShikshaMitra.HR.Payroll.Statutory;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicYears;
using Shouldly;
using Volo.Abp;
using Volo.Abp.BlobStoring;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Volo.Abp.Validation;
using Xunit;

namespace ShikshaMitra.HR.Employees.Onboarding;

public partial class EmployeeApplicationAppService_Tests : EmployeeWorkShiftTestBase, IAsyncLifetime
{
	private readonly IEmployeeApplicationAppService _applications;
	private readonly IEmployeePersonalInfoAppService _personalInfoAppService;
	private readonly IRepository<EmployeeApplication, Guid> _applicationRepository;
	private readonly FakeEmployeeOnboardingInvitationEmailService _emailService;
	private readonly FakeEmployeeEmailService _welcomeEmailService;
	private readonly IBlobContainer _blobContainer;
	private readonly EmployeeDocumentManager _employeeDocumentManager;
	private readonly IRepository<HrPolicyAssignment, Guid> _assignmentRepository;
	private readonly IWorkCalendarPolicyAppService _workCalendars;
	private readonly IPayrollPolicyAppService _payrollPolicies;
	private readonly IAttendancePolicyAppService _attendancePolicies;
	private readonly IRepository<LeavePolicy, Guid> _leavePolicyRepository;
	private readonly LeavePolicyManager _leavePolicyManager;
	private readonly IAcademicYearRepository _academicYearRepository;
	private readonly AcademicYearManager _academicYearManager;
	private readonly IIdentityRoleRepository _roleRepository;

	private readonly IEmployeeRepository _employeeRepository;
	private readonly IRepository<UserScopeAssignment, Guid> _scopeRepository;
	private readonly ICurrentTenant _currentTenant;
	private readonly IUnitOfWorkManager _unitOfWorkManager;
	private readonly IGuidGenerator _guidGenerator;

	public EmployeeApplicationAppService_Tests()
	{
		_applications = GetRequiredService<IEmployeeApplicationAppService>();
		_personalInfoAppService = GetRequiredService<IEmployeePersonalInfoAppService>();
		_applicationRepository = GetRequiredService<IRepository<EmployeeApplication, Guid>>();
		_emailService = GetRequiredService<FakeEmployeeOnboardingInvitationEmailService>();
		_welcomeEmailService = GetRequiredService<FakeEmployeeEmailService>();
		_blobContainer = GetRequiredService<IBlobContainer>();
		_employeeDocumentManager = GetRequiredService<EmployeeDocumentManager>();
		_assignmentRepository = GetRequiredService<IRepository<HrPolicyAssignment, Guid>>();
		_workCalendars = GetRequiredService<IWorkCalendarPolicyAppService>();
		_payrollPolicies = GetRequiredService<IPayrollPolicyAppService>();
		_attendancePolicies = GetRequiredService<IAttendancePolicyAppService>();
		_leavePolicyRepository = GetRequiredService<IRepository<LeavePolicy, Guid>>();
		_leavePolicyManager = GetRequiredService<LeavePolicyManager>();
		_academicYearRepository = GetRequiredService<IAcademicYearRepository>();
		_academicYearManager = GetRequiredService<AcademicYearManager>();
		_roleRepository = GetRequiredService<IIdentityRoleRepository>();

		_employeeRepository = GetRequiredService<IEmployeeRepository>();
		_scopeRepository = GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		_currentTenant = GetRequiredService<ICurrentTenant>();
		_unitOfWorkManager = GetRequiredService<IUnitOfWorkManager>();
		_guidGenerator = GetRequiredService<IGuidGenerator>();
	}

	public Task InitializeAsync() => WithUnitOfWorkAsync(() => OnboardingOperatorFixture.GrantSchoolScopeAsync(ServiceProvider));
	public Task DisposeAsync() => Task.CompletedTask;

	[Fact]
	public async Task Missing_operator_cannot_read_applications_even_with_claimed_admin_role()
	{
		var invite = await CreateInviteAsync($"scope-{Guid.NewGuid():N}@example.test");
		using var actor = GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
			[new Claim(AbpClaimTypes.UserId, Guid.NewGuid().ToString()), new Claim(AbpClaimTypes.Role, "admin")], "Test")));
		await Should.ThrowAsync<Volo.Abp.Authorization.AbpAuthorizationException>(() => _applications.GetListAsync(new()));
		await Should.ThrowAsync<Volo.Abp.Authorization.AbpAuthorizationException>(() => _applications.GetAsync(invite.Application.Id));
	}

	[Fact]
	public async Task CreateAsync_Should_Store_Copyable_Token_And_Send_Email()
	{
		_emailService.Reset();

		var invite = await CreateInviteAsync($"onboarding.invite.{Guid.NewGuid():N}@test.com");

		invite.Token.ShouldNotBeNullOrWhiteSpace();
		invite.PublicPath.ShouldBe($"/employee-application#token={invite.Token}");
		invite.Application.PublicPath.ShouldBe(invite.PublicPath);
		invite.EmailDeliverySucceeded.ShouldBeTrue();
		invite.EmailDeliveryMessage.ShouldBe("Invite email sent.");

		var sent = _emailService.Sent.Single();
		sent.ApplicationId.ShouldBe(invite.Application.Id);
		sent.Email.ShouldBe(invite.Application.Email);
		sent.PublicPath.ShouldBe(invite.PublicPath);

		var persisted = await _applicationRepository.GetAsync(invite.Application.Id);
		persisted.EncryptedToken.ShouldNotBeNullOrWhiteSpace();
		persisted.TokenHash.ShouldNotBe(invite.Token);

		var detail = await _applications.GetAsync(invite.Application.Id);
		detail.PublicPath.ShouldBe(invite.PublicPath);

		var publicApplication = await _applications.GetPublicAsync(invite.Token);
		publicApplication.Id.ShouldBe(invite.Application.Id);
		publicApplication.CanSubmit.ShouldBeTrue();
		publicApplication.FullName.ShouldBe(invite.Application.FullName);
		publicApplication.FirstName.ShouldBe(invite.Application.FirstName);
		publicApplication.LastName.ShouldBe(invite.Application.LastName);
		publicApplication.Email.ShouldBe(invite.Application.Email);
		publicApplication.MobileNo.ShouldBe(invite.Application.MobileNo);
	}

	[Theory]
	[InlineData(EmployeeApplicationStatus.InvitationSent, true)]
	[InlineData(EmployeeApplicationStatus.Rejected, false)]
	[InlineData(EmployeeApplicationStatus.Withdrawn, false)]
	public async Task Public_read_retains_unavailable_state_and_assignment_without_candidate_prefill(
		EmployeeApplicationStatus status,
		bool expired)
	{
		var token = Guid.NewGuid().ToString("N");
		var now = DateTime.UtcNow;
		var application = new EmployeeApplication(
			_guidGenerator.Create(),
			_currentTenant.Id,
			($"EA-INACTIVE-{Guid.NewGuid():N}")[..40],
			HashTokenForTest(token),
			GetRequiredService<Volo.Abp.Security.Encryption.IStringEncryptionService>().Encrypt(token),
			now.AddDays(expired ? -1 : 1),
			now.AddDays(-2),
			"Closed",
			"Public",
			"Candidate",
			$"onboarding.closed.{Guid.NewGuid():N}@test.com",
			"9876500001",
			"Teacher",
			"Primary");
		application.SetWorkAssignment(EmployeeWorkAssignmentModes.SchoolWide, null, null, [], []);
		if (status != EmployeeApplicationStatus.InvitationSent)
		{
			application.ChangeStatus(status, "Synthetic closed invitation");
		}
		await _applicationRepository.InsertAsync(application, autoSave: true);

		(await _applications.GetAsync(application.Id)).PublicPath.ShouldBeNull();
		var result = await _applications.GetPublicAsync(token);

		result.Id.ShouldBe(application.Id);
		result.Status.ShouldBe(status);
		result.IsExpired.ShouldBe(expired);
		result.CanSubmit.ShouldBeFalse();
		result.WorkAssignment!.Mode.ShouldBe(EmployeeWorkAssignmentModes.SchoolWide);
		result.FullName.ShouldBeEmpty();
		result.FirstName.ShouldBeNull();
		result.MiddleName.ShouldBeNull();
		result.LastName.ShouldBeNull();
		result.Email.ShouldBeNull();
		result.MobileNo.ShouldBeNull();
	}

	[Fact]
	public async Task CreateAsync_Should_Create_Invite_When_Email_Send_Fails()
	{
		_emailService.Reset();
		_emailService.FailNextSend = true;

		var invite = await CreateInviteAsync($"onboarding.emailfail.{Guid.NewGuid():N}@test.com");

		invite.EmailDeliverySucceeded.ShouldBeFalse();
		invite.EmailDeliveryMessage.ShouldBe("Invite was created, but email could not be sent.");
		invite.PublicPath.ShouldBe($"/employee-application#token={invite.Token}");
		_emailService.Sent.Single().ApplicationId.ShouldBe(invite.Application.Id);

		var persisted = await _applicationRepository.GetAsync(invite.Application.Id);
		persisted.EncryptedToken.ShouldNotBeNullOrWhiteSpace();
	}

	[Fact]
	public async Task CreateAsync_Should_Create_Unique_Application_Numbers_Within_The_Same_Second()
	{
		_emailService.Reset();
		var invitations = new List<EmployeeApplicationInviteDto>();
		for (var index = 0; index < 8; index++)
		{
			invitations.Add(await CreateInviteAsync(
				$"onboarding.number.{index}.{Guid.NewGuid():N}@test.com"));
		}

		invitations
			.Select(invitation => invitation.Application.ApplicationNumber)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.Count()
			.ShouldBe(invitations.Count);
		invitations.Select(invitation => invitation.Token).Distinct().Count()
			.ShouldBe(invitations.Count);
		_emailService.Sent.Count.ShouldBe(invitations.Count);
	}

	[Fact]
	public async Task CreateAsync_Should_Reject_Duplicate_Email_For_Open_Application()
	{
		_emailService.Reset();
		var email = $"onboarding.duplicate.open.{Guid.NewGuid():N}@test.com";
		await CreateInviteAsync(email);

		var exception = await Should.ThrowAsync<BusinessException>(() =>
			CreateInviteAsync(email.ToUpperInvariant()));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeApplicationEmailAlreadyInUse);
		exception.Message.ShouldContain("already uses this email");
		_emailService.Sent.Count.ShouldBe(1);
	}

	[Fact]
	public async Task CreateAsync_Should_Reject_Duplicate_Email_For_Existing_Employee()
	{
		_emailService.Reset();
		var email = $"onboarding.duplicate.employee.{Guid.NewGuid():N}@test.com";
		var personalInfo = await BuildPersonalInfoAsync();
		personalInfo.Email = email;
		await _personalInfoAppService.CreateAsync(personalInfo);

		var exception = await Should.ThrowAsync<BusinessException>(() =>
			CreateInviteAsync(email));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeApplicationEmailAlreadyInUse);
		exception.Message.ShouldContain("already uses this email");
	}

	[Fact]
	public async Task CreateAsync_Should_Require_Email()
	{
		await Should.ThrowAsync<AbpValidationException>(() =>
			_applications.CreateAsync(new CreateEmployeeApplicationInviteDto
			{
				FirstName = "Missing",
				LastName = "Email",
				MobileNo = "9876500999",
				PositionAppliedFor = "Teacher"
			}));
	}

	[Fact]
	public async Task GetAsync_Should_Not_Return_PublicPath_For_Legacy_Invite_Without_Encrypted_Token()
	{
		_emailService.Reset();
		var now = DateTime.UtcNow;
		var legacy = new EmployeeApplication(
			_guidGenerator.Create(),
			_currentTenant.Id,
			($"EA-LEGACY-{Guid.NewGuid():N}")[..40],
			HashTokenForTest(Guid.NewGuid().ToString("N")),
			null,
			now.AddDays(30),
			now,
			"Legacy",
			null,
			"Invite",
			$"legacy.invite.{Guid.NewGuid():N}@test.com",
			"9876500888",
			"Teacher",
			"Primary");
		legacy = await _applicationRepository.InsertAsync(legacy, autoSave: true);

		var detail = await _applications.GetAsync(legacy.Id);
		detail.PublicPath.ShouldBeNull();

		var regenerated = await _applications.RegenerateLinkAsync(legacy.Id);
		regenerated.PublicPath.ShouldBe($"/employee-application#token={regenerated.Token}");
		regenerated.Application.PublicPath.ShouldBe(regenerated.PublicPath);
		_emailService.Sent.Single().ApplicationId.ShouldBe(legacy.Id);

		var regeneratedDetail = await _applications.GetAsync(legacy.Id);
		regeneratedDetail.PublicPath.ShouldBe(regenerated.PublicPath);
	}

	[Fact]
	public async Task GetAsync_Should_Not_Fail_When_Stored_Encrypted_Token_Cannot_Be_Decrypted()
	{
		_emailService.Reset();
		var now = DateTime.UtcNow;
		var token = Guid.NewGuid().ToString("N");
		var application = new EmployeeApplication(
			_guidGenerator.Create(),
			_currentTenant.Id,
			($"EA-BADTOKEN-{Guid.NewGuid():N}")[..40],
			HashTokenForTest(token),
			"not-an-encrypted-token",
			now.AddDays(30),
			now,
			"Bad",
			null,
			"Token",
			$"bad.token.{Guid.NewGuid():N}@test.com",
			"9876500777",
			"Teacher",
			"Primary");
		application = await _applicationRepository.InsertAsync(application, autoSave: true);

		var detail = await _applications.GetAsync(application.Id);

		detail.PublicPath.ShouldBeNull();
		var publicApplication = await _applications.GetPublicAsync(token);
		publicApplication.Id.ShouldBe(application.Id);
	}

	[Fact]
	public async Task RegenerateLinkAsync_Should_Store_New_Copyable_Token_And_Invalidate_Old_Token()
	{
		_emailService.Reset();
		var invite = await CreateInviteAsync($"onboarding.regen.{Guid.NewGuid():N}@test.com");
		var oldToken = invite.Token;

		var regenerated = await _applications.RegenerateLinkAsync(invite.Application.Id);

		regenerated.Token.ShouldNotBe(oldToken);
		regenerated.PublicPath.ShouldBe($"/employee-application#token={regenerated.Token}");
		regenerated.Application.PublicPath.ShouldBe(regenerated.PublicPath);
		regenerated.EmailDeliverySucceeded.ShouldBeTrue();
		_emailService.Sent.Count.ShouldBe(2);

		await Should.ThrowAsync<BusinessException>(() => _applications.GetPublicAsync(oldToken));
		var publicApplication = await _applications.GetPublicAsync(regenerated.Token);
		publicApplication.Id.ShouldBe(invite.Application.Id);
	}

	[Fact]
	public async Task RegenerateLinkAsync_Should_Reject_Submitted_Application_Without_Mutating_Submission()
	{
		var submitted = await CreateSubmittedApplicationAsync("regen-submitted");
		var before = await _applicationRepository.GetAsync(submitted.Id);

		var exception = await Should.ThrowAsync<BusinessException>(() =>
			_applications.RegenerateLinkAsync(submitted.Id));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeApplicationInvalidStatusTransition);
		var after = await _applicationRepository.GetAsync(submitted.Id);
		after.Status.ShouldBe(EmployeeApplicationStatus.Applied);
		after.SubmittedAt.ShouldBe(before.SubmittedAt);
		after.TokenHash.ShouldBe(before.TokenHash);
	}

	[Fact]
	public async Task FinalizeAsync_Should_Preserve_Submitted_Work_Locations_And_Reject_Invalid_Overrides()
	{
		using var admin = GetRequiredService<ICurrentPrincipalAccessor>().Change(await BuildAdminPrincipalAsync());
		await CreateDefaultPoliciesAsync();
		var submitted = await CreateSubmittedApplicationAsync("history",
		[
			new()
			{
				MediumStageName = "Day school", Designation = "Teacher", City = "Sector 1, Pune (East)",
				State = new() { Name = "Maharashtra", IsoCode = "MH" },
				StartDate = new DateTime(2020, 1, 1), EndDate = new DateTime(2020, 1, 1)
			},
			new()
			{
				MediumStageName = "Ongoing", Designation = "Teacher", StartDate = new DateTime(2021, 1, 1),
				Country = new() { Name = "Korea, Republic of", IsoCode = "KR" }
			}
		]);
		var saved = (await _applications.GetAsync(submitted.Id)).WorkExperiences;
		saved[0].City.ShouldBe("Sector 1, Pune (East)");
		saved[0].State!.IsoCode.ShouldBe("MH");
		saved[0].Country.ShouldBeNull();
		saved[1].State.ShouldBeNull();
		saved[1].Country!.Name.ShouldBe("Korea, Republic of");
		var personal = await BuildPersonalInfoAsync();
		personal.EmployeeGroup = EmployeeGroupType.NonTeaching;
		var finalize = new FinalizeEmployeeApplicationDto
		{
			PersonalInfo = personal,
			Salary = await BuildSalaryAsync(),
			WorkExperiences = [new() { MediumStageName = "Future", Designation = "Teacher", StartDate = new DateTime(9999, 1, 1) }]
		};
		var error = await Should.ThrowAsync<AbpValidationException>(() => _applications.FinalizeAsync(submitted.Id, finalize));
		error.ValidationErrors.ShouldContain(x => HasValidationMember(x, "workExperiences[0].startDate"));
		(await _applicationRepository.GetAsync(submitted.Id)).FinalizedEmployeeId.ShouldBeNull();
		(await _employeeRepository.GetListAsync(x => x.Email == personal.Email)).ShouldBeEmpty();

		finalize.WorkExperiences = [];
		var result = await _applications.FinalizeAsync(submitted.Id, finalize);
		var history = await GetRequiredService<WorkExperienceContracts.IEmployeeWorkExperienceAppService>().GetAsync(result.Employee.Id);
		history.Count.ShouldBe(2);
		history[0].City.ShouldBe(saved[0].City);
		history[0].State!.IsoCode.ShouldBe("MH");
		history[0].Country.ShouldBeNull();
		history[0].StartDate.ShouldBe(new DateTime(2020, 1, 1));
		history[0].EndDate.ShouldBe(history[0].StartDate);
		history[1].State.ShouldBeNull();
		history[1].Country!.Name.ShouldBe("Korea, Republic of");
		history[1].EndDate.ShouldBeNull();
	}

	[Fact]
	public async Task FinalizeAsync_Should_Create_Default_Policy_Assignment_When_Override_Is_Missing()
	{
		using var admin = GetRequiredService<ICurrentPrincipalAccessor>().Change(await BuildAdminPrincipalAsync());
		await CreateDefaultPoliciesAsync();
		var salary = await BuildSalaryAsync();

		var invite = await _applications.CreateAsync(new CreateEmployeeApplicationInviteDto
		{
			FirstName = "Onboard",
			LastName = "Default",
			Email = $"onboarding.default.{Guid.NewGuid():N}@test.com",
			MobileNo = "9876500001",
			PositionAppliedFor = "Teacher",
			DepartmentAppliedFor = "Primary"
		});
		var submitted = await WithTransactionalUnitOfWorkAsync(() => _applications.SubmitPublicAsync(
			invite.Token,
			BuildSubmitDto($"onboarding.submitted.{Guid.NewGuid():N}@test.com"),
			new EmployeeApplicationFileInput
			{
				FileName = "resume.pdf",
				ContentType = "application/pdf",
				Content = BuildMinimalPdf(),
				Size = BuildMinimalPdf().Length
			},
			new EmployeeApplicationFileInput
			{
				FileName = "photo.png",
				ContentType = "image/png",
				Content = BuildMinimalPng(),
				Size = BuildMinimalPng().Length
			}));

		var personalInfo = await BuildPersonalInfoAsync();
		personalInfo.EmployeeGroup = EmployeeGroupType.NonTeaching;
		var result = await _applications.FinalizeAsync(submitted.Id, new FinalizeEmployeeApplicationDto
		{
			PersonalInfo = personalInfo,
			Salary = salary
		});
		result.Employee.EmployeeStatusType.ShouldBe(EmployeeStatusType.Inactive);

		var assignments = await _assignmentRepository.GetListAsync(x =>
			x.IsActive &&
			x.TargetType == HrPolicyAssignmentTargetType.Employee &&
			x.TargetKey == result.Employee.Id.ToString("D").ToLowerInvariant());

		assignments.ShouldContain(x =>
			x.AssignmentReason == "Staff onboarding default policy assignment" &&
			x.AttendancePolicyId != Guid.Empty &&
			x.PayrollPolicyId != Guid.Empty &&
			x.LeavePolicyId.HasValue &&
			x.LeavePolicyId.Value != Guid.Empty &&
			x.EffectiveFrom == new DateTime(2026, 4, 1));
		(await _scopeRepository.GetListAsync(x => x.UserId == result.Employee.UserId)).ShouldBeEmpty();
	}

	[Fact]
	public async Task FinalizeAsync_Should_Create_Teaching_Scope_In_The_Finalization_Transaction()
	{
		using var admin = GetRequiredService<ICurrentPrincipalAccessor>().Change(await BuildAdminPrincipalAsync());
		var academicYearId = await CreateDefaultPoliciesAsync();
		var salary = await BuildSalaryAsync();
		var submitted = await CreateSubmittedApplicationAsync("teaching-scope");
		var personalInfo = await BuildPersonalInfoAsync();
		personalInfo.EmployeeGroup = EmployeeGroupType.Teaching;

		var result = await _applications.FinalizeAsync(submitted.Id, new FinalizeEmployeeApplicationDto
		{
			PersonalInfo = personalInfo,
			Salary = salary,
			AcademicYearId = academicYearId,
			AcademicScopes = [new EmployeeApplicationAcademicScopeDto()]
		});

		result.Application.Status.ShouldBe(EmployeeApplicationStatus.Finalized);
		result.Employee.UserId.ShouldNotBeNull();
		var scopes = await _scopeRepository.GetListAsync(x =>
			x.UserId == result.Employee.UserId &&
			x.AcademicYearId == academicYearId);
		scopes.Count.ShouldBe(1);
		scopes[0].Description.ShouldBe("Staff onboarding academic permission");
	}

	[Fact]
	public async Task FinalizeAsync_Should_Roll_Back_Employee_When_Teaching_Scope_Is_Invalid()
	{
		using var admin = GetRequiredService<ICurrentPrincipalAccessor>().Change(await BuildAdminPrincipalAsync());
		await CreateDefaultPoliciesAsync();
		var salary = await BuildSalaryAsync();
		var submitted = await CreateSubmittedApplicationAsync("invalid-teaching-scope");
		var personalInfo = await BuildPersonalInfoAsync();
		personalInfo.EmployeeGroup = EmployeeGroupType.Teaching;
		var employeeEmail = personalInfo.Email!;

		var exception = await Should.ThrowAsync<BusinessException>(() =>
			_applications.FinalizeAsync(submitted.Id, new FinalizeEmployeeApplicationDto
			{
				PersonalInfo = personalInfo,
			Salary = salary,
				AcademicYearId = Guid.NewGuid(),
				AcademicScopes = [new EmployeeApplicationAcademicScopeDto()]
			}));
		exception.Code.ShouldBe(UserScopeErrorCodes.InvalidReferences);

		using var verificationUow = _unitOfWorkManager.Begin(requiresNew: true);
		var application = await _applicationRepository.GetAsync(submitted.Id);
		application.Status.ShouldBe(EmployeeApplicationStatus.Applied);
		application.FinalizedEmployeeId.ShouldBeNull();
		var employees = await _employeeRepository.GetListAsync(x => x.Email == employeeEmail);
		employees.ShouldBeEmpty();
		await verificationUow.CompleteAsync();
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("application/octet-stream")]
	public async Task GetResumeAsync_Should_Serve_Legacy_Content_Type_After_Content_Validation(
		string? storedContentType)
	{
		var submitted = await CreateSubmittedApplicationAsync(
			$"legacy-resume-{Guid.NewGuid():N}");
		var content = ValidPdfContent();
		await SetLegacyResumeAsync(submitted.Id, content, storedContentType);

		var resume = await _applications.GetResumeAsync(submitted.Id);

		resume.ShouldNotBeNull();
		resume!.FileName.ShouldBe("resume.pdf");
		resume.ContentType.ShouldBe("application/pdf");
		resume.Content.ShouldBe(content);
	}

	[Fact]
	public async Task FinalizeAsync_Should_Attach_Legacy_Generic_Content_Type_Resume()
	{
		using var admin = GetRequiredService<ICurrentPrincipalAccessor>().Change(await BuildAdminPrincipalAsync());
		_welcomeEmailService.Reset();
		await CreateDefaultPoliciesAsync();
		var salary = await BuildSalaryAsync();
		var submitted = await CreateSubmittedApplicationAsync("legacy-finalize-resume");
		await SetLegacyResumeAsync(
			submitted.Id,
			ValidPdfContent(),
			"application/octet-stream");

		var result = await _applications.FinalizeAsync(
			submitted.Id,
			new FinalizeEmployeeApplicationDto
			{
				PersonalInfo = await BuildPersonalInfoAsync(),
				Salary = salary,
				AttachResumeAsDocument = true,
				UseSubmittedPhoto = true
			});

		result.Application.Status.ShouldBe(EmployeeApplicationStatus.Finalized);
		var documents = await _employeeDocumentManager.GetDocumentsAsync(result.Employee.Id);
		documents.Single().DocumentName.ShouldBe("resume.pdf");
		documents.Single().ContentType.ShouldBe("application/pdf");
		var checklist = await GetRequiredService<Documents.IEmployeeDocumentAppService>().GetChecklistAsync(result.Employee.Id, 1, 20, "resume.pdf");
		var resume = checklist.Items.Single();
		resume.IsUnclassified.ShouldBeTrue();
		resume.UploadedDoc!.DocumentId.ShouldBe(documents.Single().Id);
		_welcomeEmailService.Sent.Single().Email.ShouldBe(result.Employee.Email);
		_welcomeEmailService.Sent.Single().Username.ShouldNotBe(result.Employee.Email);
		result.Employee.ProfilePictureBlobName.ShouldNotBeNullOrWhiteSpace();
		(await _blobContainer.ExistsAsync(result.Employee.ProfilePictureBlobName!))
			.ShouldBeTrue();
	}

	[Fact]
	public async Task FinalizeAsync_Should_Not_Run_PostCommit_Effects_When_Late_Upload_Validation_Fails()
	{
		using var admin = GetRequiredService<ICurrentPrincipalAccessor>().Change(await BuildAdminPrincipalAsync());
		_welcomeEmailService.Reset();
		await CreateDefaultPoliciesAsync();
		var salary = await BuildSalaryAsync();
		var submitted = await CreateSubmittedApplicationAsync("rollback-external-effects");
		await SetLegacyResumeAsync(
			submitted.Id,
			Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>"),
			"application/octet-stream");
		var personalInfo = await BuildPersonalInfoAsync();
		var employeeEmail = personalInfo.Email!;

		await Should.ThrowAsync<BusinessException>(() =>
			_applications.FinalizeAsync(
				submitted.Id,
				new FinalizeEmployeeApplicationDto
				{
					PersonalInfo = personalInfo,
			Salary = salary,
					AttachResumeAsDocument = true,
					UseSubmittedPhoto = true
				}));

		_welcomeEmailService.Sent.ShouldBeEmpty();
		var testFixtureEmployee = (await _employeeRepository.GetListAsync(
			employee => employee.Email == employeeEmail)).Single();
		testFixtureEmployee.ProfilePictureBlobName.ShouldBeNull();
		(await _applicationRepository.GetAsync(submitted.Id)).Status
			.ShouldBe(EmployeeApplicationStatus.Applied);
	}

	[Theory]
	[InlineData("missing-category")]
	[InlineData("invalid-category")]
	[InlineData("missing-family-caste")]
	[InlineData("missing-employee-group")]
	public async Task FinalizeAsync_Should_Reject_Invalid_Personal_Info_Before_Employee_Creation(string scenario)
	{
		using var admin = GetRequiredService<ICurrentPrincipalAccessor>().Change(await BuildAdminPrincipalAsync());
		await CreateDefaultPoliciesAsync();
		var salary = await BuildSalaryAsync();
		var submitted = await CreateSubmittedApplicationAsync(scenario);
		var personalInfo = await BuildPersonalInfoAsync();
		var employeeEmail = personalInfo.Email!;
		switch (scenario)
		{
			case "missing-category":
				personalInfo.CastType = null;
				break;
			case "invalid-category":
				personalInfo.CastType = (CastType)99;
				break;
			case "missing-family-caste":
				personalInfo.FamilyCaste = " ";
				break;
			case "missing-employee-group":
				personalInfo.EmployeeGroup = null;
				break;
		}

		await Should.ThrowAsync<AbpValidationException>(() =>
			_applications.FinalizeAsync(submitted.Id, new FinalizeEmployeeApplicationDto
			{
				PersonalInfo = personalInfo,
			Salary = salary
			}));

		(await _employeeRepository.GetListAsync(x => x.Email == employeeEmail)).ShouldBeEmpty();
		(await _applicationRepository.GetAsync(submitted.Id)).Status.ShouldBe(EmployeeApplicationStatus.Applied);
	}

	[Fact]
	public async Task SubmitPublicAsync_Should_Validate_Reported_Bad_Payload_Before_Persistence()
	{
		var invite = await CreateInviteAsync($"onboarding.invalid.{Guid.NewGuid():N}@test.com");

		var input = BuildSubmitDto($"onboarding.invalid.submit.{Guid.NewGuid():N}@test.com");
		input.PersonalInfo.MobileNo = "20938740982304";
		input.PersonalInfo.DateOfBirth = new DateTime(2026, 6, 13);
		input.PersonalInfo.FamilyCaste = " ";
		input.PersonalInfo.State = new EmployeeApplicationLocationInfo
		{
			Name = "guyjuart",
			IsoCode = "32423"
		};
		input.WorkExperiences =
		[
			new EmployeeApplicationWorkExperienceDto
			{
				MediumStageName = "Future School",
				Designation = "Teacher",
				StartDate = new DateTime(2026, 6, 14),
				EndDate = new DateTime(2026, 6, 15)
			}
		];

		var validationResults = PublicEmployeeApplicationSubmitValidation.Validate(input, new DateOnly(2026, 6, 13));
		validationResults.ShouldContain(x => HasValidationMember(x, "personalInfo.mobileNo"));
		validationResults.ShouldContain(x => HasValidationMember(x, "personalInfo.dateOfBirth"));
		validationResults.ShouldContain(x => HasValidationMember(x, "personalInfo.familyCaste"));
		validationResults.ShouldContain(x => HasValidationMember(x, "personalInfo.state.isoCode"));
		validationResults.ShouldContain(x => HasValidationMember(x, "workExperiences[0].startDate"));
		validationResults.ShouldContain(x => HasValidationMember(x, "workExperiences[0].endDate"));

		var exception = await Should.ThrowAsync<AbpValidationException>(() =>
			_applications.SubmitPublicAsync(invite.Token, input, null, null));
		exception.ValidationErrors.ShouldNotBeEmpty();

		var application = await _applicationRepository.GetAsync(invite.Application.Id);
		application.SubmittedAt.ShouldBeNull();
		application.Status.ShouldBe(EmployeeApplicationStatus.InvitationSent);
	}

	[Fact]
	public async Task SubmitPublicAsync_Should_Reject_Mismatched_Resume_Content_Type()
	{
		var invite = await CreateInviteAsync($"onboarding.mime.{Guid.NewGuid():N}@test.com");
		var input = BuildSubmitDto($"onboarding.mime.submit.{Guid.NewGuid():N}@test.com");

		var exception = await Should.ThrowAsync<BusinessException>(() =>
			_applications.SubmitPublicAsync(
				invite.Token,
				input,
				new EmployeeApplicationFileInput
				{
					FileName = "resume.pdf",
					ContentType = "text/html",
					Content = BuildMinimalPdf(),
					Size = BuildMinimalPdf().Length
				},
				new EmployeeApplicationFileInput
				{
					FileName = "photo.png",
					ContentType = "image/png",
					Content = BuildMinimalPng(),
					Size = BuildMinimalPng().Length
				}));

		exception.Code.ShouldBe(HRErrorCodes.EmployeeApplicationInvalidUpload);
		var application = await _applicationRepository.GetAsync(invite.Application.Id);
		application.Status.ShouldBe(EmployeeApplicationStatus.InvitationSent);
		application.SubmittedAt.ShouldBeNull();
	}

	[Theory]
	[InlineData(2026, 7, 25, 18, 29, 2026, 7, 25)]
	[InlineData(2026, 7, 25, 18, 30, 2026, 7, 26)]
	public void Institution_Date_Should_Use_India_Midnight(
		int year,
		int month,
		int day,
		int hour,
		int minute,
		int expectedYear,
		int expectedMonth,
		int expectedDay)
	{
		var utc = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Utc);

		PublicEmployeeApplicationSubmitValidation.GetInstitutionDate(utc)
			.ShouldBe(new DateOnly(expectedYear, expectedMonth, expectedDay));
	}

	private static bool HasValidationMember(System.ComponentModel.DataAnnotations.ValidationResult validationResult, string memberName) =>
		validationResult.MemberNames.Any(member =>
			member.EndsWith(memberName, StringComparison.OrdinalIgnoreCase));

	private async Task<CreateEmployeePersonalInfoDto> BuildPersonalInfoAsync()
	{
		return new CreateEmployeePersonalInfoDto
		{
			FirstName = "Onboard",
			LastName = "Default",
			MobileNo = "9876500003",
			Email = $"onboarding.finalize.{Guid.NewGuid():N}@test.com",
			PanNo = UniquePan(),
			AdharNo = UniqueAdhar(),
			DateOfBirth = DateOnly.FromDateTime(new DateTime(1990, 5, 15)),
			GenderType = GenderType.Female,
			CastType = CastType.General,
			FamilyCaste = "General",
			DateOfJoining = new DateOnly(2026, 4, 1),
			EmployeeStatusType = EmployeeStatusType.Active,
			EmployeeGroup = EmployeeGroupType.NonTeaching,
			RoleId = await EnsureRoleExistsAsync(),
			InitialWorkShiftAssignment = await InitialWorkShiftAsync(await EnsureShiftExistsAsync(), new DateOnly(2026, 4, 1))
		};
	}



	private async Task<ClaimsPrincipal> BuildAdminPrincipalAsync()
	{
		using var uow = _unitOfWorkManager.Begin(requiresNew: true);
		var users = GetRequiredService<IdentityUserManager>();
		var role = (await _roleRepository.GetListAsync()).FirstOrDefault(x => x.Name == "admin")
			?? await _roleRepository.InsertAsync(new IdentityRole(Guid.NewGuid(), "admin", _currentTenant.Id), autoSave: true);
		var id = Guid.NewGuid();
		var user = new IdentityUser(id, $"onboarding-admin-{id:N}", $"onboarding-admin-{id:N}@test.com", _currentTenant.Id);
		(await users.CreateAsync(user, "Test@1234")).Succeeded.ShouldBeTrue();
		(await users.AddToRoleAsync(user, role.Name)).Succeeded.ShouldBeTrue();
		await uow.CompleteAsync();
		return new ClaimsPrincipal(new ClaimsIdentity(new[]
		{
			new Claim(AbpClaimTypes.UserId, id.ToString()), new Claim(AbpClaimTypes.UserName, user.UserName),
			new Claim(AbpClaimTypes.Role, role.Name)
		}, "Test"));
	}

	private async Task<SaveEmployeeCompensationDto> BuildSalaryAsync()
	{
		var month = DateTime.SpecifyKind((await GetRequiredService<HrSchoolClock>().ReadAsync()).Month, DateTimeKind.Utc);
		var component = await GetRequiredService<IRepository<EarningComponent, Guid>>().InsertAsync(new EarningComponent(
			Guid.NewGuid(), _currentTenant.Id, $"Onboarding Basic {Guid.NewGuid():N}", null, EarningComponentType.Fixed,
			CalculationType.Amount, 0m, null, null, ComponentDependency.None, true), autoSave: true);
		var templates = GetRequiredService<ISalaryTemplateAppService>();
		var input = new SaveSalaryTemplateDto
		{
			StatutoryProfile = "IN-GJ",
			Name = $"Onboarding salary {Guid.NewGuid():N}", DefaultSalaryBasis = "GROSS",
			DefaultEsiManagementMode = "EXTERNAL", DefaultEsiExternalReason = "Synthetic component-only fixture",
			SampleMonthlyAmount = 50000m, SampleEffectiveMonth = month, IdempotencyKey = Guid.NewGuid().ToString("N"),
			Rules = [new SalaryTemplateRuleDto { ComponentId = component.Id, LineKind = "EARNING", SemanticType = "BASIC", FormulaType = "PERCENTAGE_OF_GROSS", Value = 100m }]
		};
		input.PreviewToken = (await templates.PreviewAsync(new PreviewSalaryTemplateRequestDto
		{
			StatutoryProfile = "IN-GJ",
			Rules = input.Rules, SalaryBasis = input.DefaultSalaryBasis, MonthlyAmount = input.SampleMonthlyAmount,
			EffectiveMonth = month, PfApplicable = false, EsiManagementMode = "EXTERNAL", EsiExternalReason = input.DefaultEsiExternalReason
		})).PreviewToken;
		var template = await templates.CreateAsync(input);
		return new SaveEmployeeCompensationDto
		{
			StatutoryProfile = "IN-GJ",
			TemplateVersionId = template.EditableVersion.Id, SalaryBasis = "GROSS", MonthlyAmount = 50000m,
			EffectiveMonth = month, PfApplicable = false, PfEnrollment = new() { Membership = "NOT_MEMBER" },
			EsiManagementMode = "EXTERNAL", EsiExternalReason = input.DefaultEsiExternalReason,
			IdempotencyKey = Guid.NewGuid().ToString("N"),
			StatutoryProfileOverride = new PayrollStatutoryProfile { ApplyPf = false, PfDisabledReason = "Synthetic optional PF opt-out", ApplyEsic = false, EsicDisabledReason = "Synthetic external ESIC" }
		};
	}

	[Fact]
	public async Task FinalizeAsync_Should_Save_Salary_Once_And_Keep_Activation_Separate()
	{
		using var admin = GetRequiredService<ICurrentPrincipalAccessor>().Change(await BuildAdminPrincipalAsync());
		await CreateDefaultPoliciesAsync();
		var submitted = await CreateSubmittedApplicationAsync("salary-finalization");
		(await _applications.GetAsync(submitted.Id)).PublicPath.ShouldBeNull();
		var input = new FinalizeEmployeeApplicationDto { PersonalInfo = await BuildPersonalInfoAsync(), Salary = await BuildSalaryAsync() };
		var first = await _applications.FinalizeAsync(submitted.Id, input);
		first.Application.PublicPath.ShouldBeNull();
		first.Employee.EmployeeStatusType.ShouldBe(EmployeeStatusType.Inactive);
		first.ActivationReadiness.CanActivate.ShouldBeTrue();
		var replay = await _applications.FinalizeAsync(submitted.Id, input);
		replay.Application.PublicPath.ShouldBeNull();
		replay.Employee.Id.ShouldBe(first.Employee.Id);
		var compensation = GetRequiredService<ICompensationRevisionAppService>();
		var history = await compensation.GetListAsync(first.Employee.Id);
		history.Items.Count.ShouldBe(1);
		history.Items[0].QuotedMonthlyAmount.ShouldBe(50000m);
		// Unsaved preview support must not bypass persisted-profile concurrency or employee access.
		var profile = await GetRequiredService<EmployeeStatutoryProfileAppService>().GetAsync(first.Employee.Id, input.Salary.EffectiveMonth.ToString("yyyy-MM"));
		var preview = new CalculateSalaryTemplateRequestDto
		{
			StatutoryProfile = "IN-GJ",
			EmployeeId = first.Employee.Id, SalaryBasis = "GROSS", MonthlyAmount = 50000m,
			EffectiveMonth = input.Salary.EffectiveMonth, PfApplicable = false, PfEnrollment = input.Salary.PfEnrollment,
			EsiManagementMode = "EXTERNAL", EsiExternalReason = input.Salary.EsiExternalReason,
			StatutoryProfileOverride = profile.Profile, StatutoryProfileConcurrencyStamp = "synthetic-stale"
		};
		var templates = GetRequiredService<ISalaryTemplateAppService>();
		(await Should.ThrowAsync<BusinessException>(() => templates.CalculateAsync(input.Salary.TemplateVersionId, preview))).Code
			.ShouldBe("HR:Payroll:StatutoryProfileConflict");
		preview.StatutoryProfileConcurrencyStamp = profile.ConcurrencyStamp;
		(await templates.CalculateAsync(input.Salary.TemplateVersionId, preview)).TargetResult.IsExact.ShouldBeTrue();
		preview.EmployeeId = Guid.NewGuid();
		await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(() => templates.CalculateAsync(input.Salary.TemplateVersionId, preview));
		input.Salary.ExpectedRevision = 1;
		input.Salary.IdempotencyKey = Guid.NewGuid().ToString("N");
		input.Salary.MonthlyAmount = 55000m;
		input.Salary.StatutoryProfileOverride = null;
		(await compensation.SaveAsync(first.Employee.Id, input.Salary)).RevisionNumber.ShouldBe(2);
		(await _employeeRepository.GetAsync(first.Employee.Id)).EmployeeStatusType.ShouldBe(EmployeeStatusType.Inactive);
	}

	[Fact]
	public async Task FinalizeAsync_Should_Reject_Missing_Salary_Before_Creating_Staff()
	{
		using var admin = GetRequiredService<ICurrentPrincipalAccessor>().Change(await BuildAdminPrincipalAsync());
		await CreateDefaultPoliciesAsync();
		var submitted = await CreateSubmittedApplicationAsync("missing-salary");
		var personal = await BuildPersonalInfoAsync();
		await Should.ThrowAsync<AbpValidationException>(() => _applications.FinalizeAsync(submitted.Id, new() { PersonalInfo = personal }));
		(await _employeeRepository.GetListAsync(x => x.Email == personal.Email)).ShouldBeEmpty();
		(await _applicationRepository.GetAsync(submitted.Id)).FinalizedEmployeeId.ShouldBeNull();
	}

	[FamilyFinancePostgresFact]
	public async Task Bug6564_failed_salary_save_rolls_back_staff_and_leaves_application_retryable()
	{
		using var admin = GetRequiredService<ICurrentPrincipalAccessor>().Change(await BuildAdminPrincipalAsync());
		await CreateDefaultPoliciesAsync();
		var submitted = await CreateSubmittedApplicationAsync("failed-salary");
		var personal = await BuildPersonalInfoAsync();
		var salary = await BuildSalaryAsync();
		var versionId = salary.TemplateVersionId;
		salary.TemplateVersionId = Guid.NewGuid();
		await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(() =>
			_applications.FinalizeAsync(submitted.Id, new() { PersonalInfo = personal, Salary = salary }));
		(await _employeeRepository.GetListAsync(x => x.Email == personal.Email)).ShouldBeEmpty();
		(await _applicationRepository.GetAsync(submitted.Id)).FinalizedEmployeeId.ShouldBeNull();
		salary.TemplateVersionId = versionId;
		var result = await _applications.FinalizeAsync(submitted.Id, new() { PersonalInfo = personal, Salary = salary });
		result.Employee.EmployeeStatusType.ShouldBe(EmployeeStatusType.Inactive);
		(await GetRequiredService<ICompensationRevisionAppService>().GetListAsync(result.Employee.Id)).Items.Count.ShouldBe(1);
	}

	private static PublicEmployeeApplicationSubmitDto BuildSubmitDto(string email) =>
		new()
		{
			PersonalInfo = new EmployeeApplicationPersonalInfoDto
			{
				FirstName = "Onboard",
				LastName = "Default",
				Email = email,
				MobileNo = "9876500002",
				SecondaryMobileNo = "8765400002",
				DateOfBirth = new DateTime(1990, 5, 15),
				Gender = 2,
				Religion = "Hindu",
				CasteType = 0,
				FamilyCaste = "General",
				MaritalStatus = 0,
				IsTeaching = true,
				Department = "Primary",
				Designation = "Teacher",
				Qualification = "B.Ed",
				Address1 = "12 School Road",
				Address2 = "Near Park",
				Country = new EmployeeApplicationLocationInfo
				{
					Name = "India",
					IsoCode = "IN"
				},
				State = new EmployeeApplicationLocationInfo
				{
					Name = "Gujarat",
					IsoCode = "GJ"
				},
				City = "Ahmedabad",
				Pincode = "380001"
			}
		};

	private async Task<Guid> CreateDefaultPoliciesAsync()
	{
		var academicYearId = await CreateAcademicYearAsync();
		var calendar = await _workCalendars.CreateAsync(new CreateUpdateWorkCalendarPolicyDto
		{
			AcademicYearId = academicYearId,
			Name = $"Onboarding Calendar {Guid.NewGuid():N}",
			Status = "active",
			EffectiveFrom = new DateTime(2026, 4, 1),
			EffectiveTo = new DateTime(2027, 3, 31),
			WeeklyOffPattern = "saturday_sunday",
			HolidaySyncMode = "linked_with_overrides"
		});
		await _payrollPolicies.CreateAsync(new CreateUpdatePayrollPolicyDto
		{
			AcademicYearId = academicYearId,
			WorkCalendarPolicyId = calendar.Id,
			Name = $"Onboarding Payroll {Guid.NewGuid():N}",
			Status = "active",
			IsDefault = true,
			DayCalculationType = "working-days",
			SaturdayWorkPolicy = "full-day",
			HolidayOverrides = new List<PayrollPolicyHolidayOverrideDto>()
		});
		await _attendancePolicies.CreateAsync(new CreateUpdateAttendancePolicyDto
		{
			AcademicYearId = academicYearId,
			WorkCalendarPolicyId = calendar.Id,
			Name = $"Onboarding Attendance {Guid.NewGuid():N}",
			Status = "active",
			IsDefault = true,
			FullDayThresholdPercentage = 75,
			HalfDayThresholdPercentage = 50,
			AbsentThresholdPercentage = 0,
			MissingPunchBehavior = "requires_review",
			ManualCorrectionAllowed = true,
			HolidayWorkBehavior = "paid"
		});
		var leavePolicy = await _leavePolicyManager.CreateAsync(
			academicYearId,
			$"Onboarding Leave Policy {Guid.NewGuid():N}",
			new DateTime(2026, 4, 1),
			new DateTime(2027, 3, 31),
			HrPolicyStatus.Active,
			true,
			[
				new LeavePolicyRuleInput(
					LeavePaidType.Paid,
					LeaveEntitlementMode.Limited,
					LeaveAccrualPolicyType.Monthly,
					12,
					false,
					null,
					false,
					null,
					true,
					0,
					30,
					true,
					null,
					false,
					true),
				new LeavePolicyRuleInput(
					LeavePaidType.Unpaid,
					LeaveEntitlementMode.Unlimited,
					LeaveAccrualPolicyType.Yearly,
					null,
					false,
					null,
					false,
					null,
					true,
					0,
					30,
					true,
					null,
					true,
					true)
			],
			"Default leave policy for onboarding finalization tests");
		await _leavePolicyRepository.InsertAsync(leavePolicy, autoSave: true);
		return academicYearId;
	}

	private async Task<Guid> CreateAcademicYearAsync()
	{
		using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
		var created = await _academicYearManager.CreateAsync(
			$"OnboardingAY-{Guid.NewGuid():N}",
			new DateTime(2026, 4, 1),
			new DateTime(2027, 3, 31));
		await _academicYearRepository.InsertAsync(created, autoSave: true);
		await uow.CompleteAsync();
		return created.Id;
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

	private Task<Guid> EnsureShiftExistsAsync() =>
		EnsureWorkShiftAsync("EmployeeApplicationAppService shift", new TimeOnly(8, 0), new TimeOnly(16, 0));

	private async Task SetLegacyResumeAsync(
		Guid applicationId,
		byte[] content,
		string? storedContentType)
	{
		var blobName = $"employee-applications/{applicationId}/resume/legacy-resume.pdf";
		await _blobContainer.SaveAsync(blobName, content, overrideExisting: true);
		var application = await _applicationRepository.GetAsync(applicationId);
		SetPrivateProperty(application, nameof(EmployeeApplication.ResumeBlobName), blobName);
		SetPrivateProperty(application, nameof(EmployeeApplication.ResumeFileName), "resume.pdf");
		SetPrivateProperty(application, nameof(EmployeeApplication.ResumeContentType), storedContentType);
		SetPrivateProperty(
			application,
			nameof(EmployeeApplication.ResumeSize),
			(long?)content.Length);
		await _applicationRepository.UpdateAsync(application, autoSave: true);
	}

	private static void SetPrivateProperty<T>(
		EmployeeApplication application,
		string propertyName,
		T value)
	{
		typeof(EmployeeApplication)
			.GetProperty(propertyName)!
			.SetValue(application, value);
	}

	private static byte[] ValidPdfContent() =>
		Encoding.UTF8.GetBytes(
			"%PDF-1.4\n1 0 obj\n<<>>\nendobj\ntrailer\n<<>>\n%%EOF");

	private static byte[] BuildMinimalPdf() =>
		[
			0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x34,
			0x0A, 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A
		];

	private static byte[] BuildMinimalPng() =>
		[
			0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
			0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
			0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
			0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
			0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
			0x54, 0x78, 0x9C, 0x62, 0x00, 0x00, 0x00, 0x02,
			0x00, 0x01, 0xE5, 0x27, 0xDE, 0xFC, 0x00, 0x00,
			0x00, 0x00, 0x49, 0x45, 0x44, 0xAE, 0x42, 0x60,
			0x82
		];

	private async Task<EmployeeApplicationInviteDto> CreateInviteAsync(string email) =>
		await _applications.CreateAsync(new CreateEmployeeApplicationInviteDto
		{
			FirstName = "Onboard",
			LastName = "Invite",
			Email = email,
			MobileNo = "9876500001",
			PositionAppliedFor = "Teacher",
			DepartmentAppliedFor = "Primary"
		});

	private async Task<EmployeeApplicationDto> CreateSubmittedApplicationAsync(
		string prefix,
		List<EmployeeApplicationWorkExperienceDto>? workExperiences = null)
	{
		var invite = await CreateInviteAsync($"onboarding.{prefix}.{Guid.NewGuid():N}@test.com");
		var input = BuildSubmitDto($"onboarding.{prefix}.submitted.{Guid.NewGuid():N}@test.com");
		input.WorkExperiences = workExperiences ?? [];
		PublicEmployeeApplicationSubmitValidation.Validate(
				input,
				PublicEmployeeApplicationSubmitValidation.GetInstitutionDate(DateTime.UtcNow))
			.ShouldBeEmpty();
		return await WithTransactionalUnitOfWorkAsync(() => _applications.SubmitPublicAsync(
			invite.Token,
			input,
			new EmployeeApplicationFileInput
			{
				FileName = "resume.pdf",
				ContentType = "application/pdf",
				Content = BuildMinimalPdf(),
				Size = BuildMinimalPdf().Length
			},
			new EmployeeApplicationFileInput
			{
				FileName = "photo.png",
				ContentType = "image/png",
				Content = BuildMinimalPng(),
				Size = BuildMinimalPng().Length
			}));
	}

	private static string HashTokenForTest(string token)
	{
		var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim()));
		return Convert.ToHexString(hash).ToLowerInvariant();
	}
}
