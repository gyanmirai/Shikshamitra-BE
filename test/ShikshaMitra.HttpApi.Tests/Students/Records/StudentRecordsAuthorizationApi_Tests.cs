using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Timetable;
using ShikshaMitra.Academic.Timetable.Timetables;
using ShikshaMitra.Common.Responses;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Data;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.Compliance;
using ShikshaMitra.Students.Enrollments.Registrations;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.Students.StudentRecords;
using ShikshaMitra.Students.ValueObjects;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using Volo.Abp.TenantManagement;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.Students.Records;

/// <summary>Real HTTP pipeline with the existing test authentication/grant checker and isolated SQLite data.</summary>
[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Students)]
public class StudentRecordsAuthorizationApi_Tests(ShikshaMitraApiTestFactory factory, ITestOutputHelper output) : ShikshaMitraApiTestBase(factory)
{
	private static readonly Guid TenantId = Guid.Parse(TestAuthHandler.TestTenantId);
	private const string DirectoryView = ShikshaMitraSubmodulePermissions.Students.Records_StudentList.View;

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Student_identifiers_round_trip_as_masked_responses_and_protected_storage()
	{
		const string aadhaar = "000000000123";
		const string parentAadhaar = "000000001234";
		const string pan = "ABCDE0000Z";
		const string account = "000000123456";
		var studentId = await InTenantAsync(TenantId, async services =>
		{
			var student = Student.CreateDirectRegistration(Guid.NewGuid(), TenantId, "Private", null, "Fixture",
				Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId,
				Factory.SeededStandardId, Factory.SeededDivisionId, new DateTimeOffset(2015, 5, 14, 0, 0, 0, TimeSpan.Zero),
				GenderEnum.Female, "9000000001");
			await services.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
			return student.Id;
		});
		var actor = await CreateActorAsync(tenantWide: true);
		using var editor = AsActor(actor, $"{DirectoryView},{ShikshaMitraSubmodulePermissions.Students.Records_StudentList.Add}," +
			$"{ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Add},{ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View}," +
			$"{ShikshaMitraSubmodulePermissions.Students.IdentityCompliance.View},{ShikshaMitraSubmodulePermissions.Students.IdentityCompliance.ManageSensitive}");
		var information = $"/api/students/records/{studentId}/information";
		var general = new UpdateGeneralInfoDto
		{
			FormNumber = "QA-S12", FirstName = "Private", LastName = "Fixture", PrimaryContactNo = "9000000001",
			DateOfBirth = new DateTimeOffset(2015, 5, 14, 0, 0, 0, TimeSpan.Zero), Gender = GenderEnum.Female,
			FamilyCast = "", City = "Surat", State = new ShikshaMitra.Common.State("Gujarat", "GJ"),
			Country = new ShikshaMitra.Common.Country("India", "IN"), AadharNo = aadhaar, PanNo = pan
		};
		using var generalResponse = await editor.PutAsJsonAsync(information + "/general", general, JsonOptions);
		generalResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await generalResponse.Content.ReadAsStringAsync());
		var generalResult = (await generalResponse.Content.ReadFromJsonAsync<Result<StudentGeneralDetailsDto>>(JsonOptions))!.Data!;
		generalResult.AdharNo.ShouldBe("XXXX-XXXX-0123"); generalResult.PanNo.ShouldBe("********000Z");
		var family = new UpdateFamilyInfoDto
		{
			MainContactRelationship = "father",
			FatherDetails = new ParentGuardianDto { FullName = "Synthetic parent", ContactNo = "9000000002", AadharNo = parentAadhaar }
		};
		using var familyResponse = await editor.PutAsJsonAsync(information + "/family", family, JsonOptions);
		familyResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await familyResponse.Content.ReadAsStringAsync());
		var familyResult = (await familyResponse.Content.ReadFromJsonAsync<Result<StudentFamilyInfoDto>>(JsonOptions))!.Data!;
		familyResult.FatherDetails!.AadharNo.ShouldBe("********1234");
		var bank = new UpdateBankDetailsDto { BankName = "Synthetic bank", AccountNo = account, AccountHolderName = "Synthetic parent" };
		using var bankResponse = await editor.PutAsJsonAsync(information + "/bank", bank, JsonOptions);
		bankResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await bankResponse.Content.ReadAsStringAsync());
		var bankResult = (await bankResponse.Content.ReadFromJsonAsync<Result<StudentBankDetailsDto>>(JsonOptions))!.Data!;
		bankResult.AccountNo.ShouldBe("********3456");

		general.PanNo = generalResult.PanNo;
		general.AadharNo = generalResult.AdharNo;
		(await editor.PutAsJsonAsync(information + "/general", general, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);
		family.FatherDetails.AadharNo = familyResult.FatherDetails.AadharNo;
		(await editor.PutAsJsonAsync(information + "/family", family, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);
		bank.AccountNo = bankResult.AccountNo;
		(await editor.PutAsJsonAsync(information + "/bank", bank, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);

		await InTenantAsync(TenantId, async services =>
		{
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var stored = await db.Database.SqlQuery<string>($"""
				SELECT "AadhaarEncrypted" AS "Value" FROM "AppStudentIdentityCompliances" WHERE "StudentId"={studentId}
				UNION ALL SELECT "PanNo" FROM "AppStudentAdditionalDetails" WHERE "Id"={studentId}
				UNION ALL SELECT "FatherDetails_AadharNo" FROM "StudentFamilyDetails" WHERE "Id"={studentId}
				UNION ALL SELECT "AccountNo" FROM "StudentBankDetails" WHERE "Id"={studentId}
				""").ToListAsync();
			stored.Count.ShouldBe(4);
			foreach (var clear in new[] { aadhaar, pan, parentAadhaar, account }) stored.Contains(clear).ShouldBeFalse();
			var identity = await services.GetRequiredService<IRepository<StudentIdentityCompliance, Guid>>().GetAsync(value => value.StudentId == studentId);
			var protection = services.GetRequiredService<IStudentIdentityProtection>();
			identity.AadhaarHash.ShouldBe(protection.AadhaarLookup(TenantId, aadhaar));
			identity.AadhaarHash.ShouldNotBe(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(aadhaar))));
			var student = await services.GetRequiredService<IStudentRepository>().GetRegistrationAggregateAsync(studentId);
			student!.AdditionalDetail!.PanNo.ShouldBe(pan);
			var savedFamily = await services.GetRequiredService<IRepository<StudentFamilyDetail, Guid>>().GetAsync(studentId);
			savedFamily.FatherDetails!.AadharNo.ShouldBe(parentAadhaar);
			var savedBank = await services.GetRequiredService<IRepository<StudentBankDetail, Guid>>().GetAsync(studentId);
			savedBank.AccountNo.ShouldBe(account);
			return true;
		});
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Pending_registration_general_edit_preserves_compliance_and_requires_sensitive_permission_for_identity_changes()
	{
		var consentDate = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);
		var studentId = await InTenantAsync(TenantId, async services =>
		{
			var student = Student.CreateDirectRegistration(Guid.NewGuid(), TenantId, "Compliance", null, "Fixture",
				Factory.SeededAcademicYearId, Factory.SeededBoardId, Factory.SeededMediumId, Factory.SeededMediumStageId,
				Factory.SeededStandardId, Factory.SeededDivisionId, new DateTimeOffset(2015, 5, 14, 0, 0, 0, TimeSpan.Zero),
				GenderEnum.Female, "9876543210");
			await services.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
			var compliance = new StudentIdentityCompliance(Guid.NewGuid(), TenantId, student.Id);
			compliance.SetAadhaar("synthetic-encrypted", "synthetic-hash", "0001", "Synthetic fixture", IdentityVerificationStatus.Verified);
			compliance.SetApaar("QA-APAAR-1", ConsentStatus.Granted, consentDate, IdentityVerificationStatus.Verified);
			compliance.SetAdministrativeIdentifiers("QA-PEN", "QA-UDISE", UdiseSyncStatus.Exported);
			compliance.MarkUdiseExported(consentDate);
			compliance.SetBenefitTracking(true, ScholarshipStatus.Approved, "Synthetic scheme", "QA-APPLICATION",
				"QA-CERTIFICATE", IdentityVerificationStatus.Verified);
			await services.GetRequiredService<IRepository<StudentIdentityCompliance, Guid>>().InsertAsync(compliance, true);
			return student.Id;
		});
		var actor = await CreateActorAsync(tenantWide: true);
		var generalPermissions = $"{DirectoryView},{ShikshaMitraSubmodulePermissions.Students.Records_StudentList.Add},{ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.Add},{ShikshaMitraSubmodulePermissions.Students.AdmissionApplications.View}";
		var viewPermissions = $"{generalPermissions},{ShikshaMitraSubmodulePermissions.Students.IdentityCompliance.View}";
		using var editor = AsActor(actor, viewPermissions);
		var route = $"/api/students/records/{studentId}/information/general";
		var input = new UpdateGeneralInfoDto
		{
			FormNumber = "QA-S4", FirstName = "Updated", LastName = "Fixture", PrimaryContactNo = "9876543210",
			DateOfBirth = new DateTimeOffset(2015, 5, 14, 0, 0, 0, TimeSpan.Zero), Gender = GenderEnum.Female,
			FamilyCast = "", City = "Surat", State = new ShikshaMitra.Common.State("Gujarat", "GJ"), Country = new ShikshaMitra.Common.Country("India", "IN"),
			AadharNo = "XXXX-XXXX-0001"
		};
		using var saved = await editor.PutAsJsonAsync(route, input, JsonOptions);
		saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		var result = (await saved.Content.ReadFromJsonAsync<Result<StudentGeneralDetailsDto>>(JsonOptions))!.Data!;
		result.FirstName.ShouldBe("Updated");
		result.ApaarConsentStatus.ShouldBe(ConsentStatus.Granted);
		result.RteStatus.ShouldBe(true);
		result.ScholarshipStatus.ShouldBe(ScholarshipStatus.Approved);
		result.UdiseStudentCode.ShouldBe("QA-UDISE");
		var stored = await InTenantAsync(TenantId, services => services.GetRequiredService<IRepository<StudentIdentityCompliance, Guid>>()
			.GetAsync(row => row.StudentId == studentId));
		stored.ApaarId.ShouldBe("QA-APAAR-1"); stored.ApaarConsentDate.ShouldBe(consentDate);
		stored.ApaarVerificationStatus.ShouldBe(IdentityVerificationStatus.Verified);
		stored.AadhaarVerificationStatus.ShouldBe(IdentityVerificationStatus.Verified);
		stored.PenNumber.ShouldBe("QA-PEN"); stored.UdiseSyncStatus.ShouldBe(UdiseSyncStatus.Exported);
		stored.UdiseLastExportedAt.ShouldBe(consentDate);
		stored.ScholarshipSchemeName.ShouldBe("Synthetic scheme"); stored.ScholarshipApplicationNo.ShouldBe("QA-APPLICATION");
		stored.CasteCertificateNo.ShouldBe("QA-CERTIFICATE"); stored.CasteCertificateVerifiedStatus.ShouldBe(IdentityVerificationStatus.Verified);

		// The general form may echo the saved identifiers even for a view-only operator.
		input.ApparId = "QA-APAAR-1";
		input.PennNo = "QA-PEN";
		using var echoed = await editor.PutAsJsonAsync(route, input, JsonOptions);
		echoed.StatusCode.ShouldBe(HttpStatusCode.OK, await echoed.Content.ReadAsStringAsync());

		using var ordinaryEditor = AsActor(actor, generalPermissions);
		input.FirstName = "Ordinary";
		input.AadharNo = null; input.ApparId = null; input.PennNo = "";
		using var ordinary = await ordinaryEditor.PutAsJsonAsync(route, input, JsonOptions);
		ordinary.StatusCode.ShouldBe(HttpStatusCode.OK, await ordinary.Content.ReadAsStringAsync());
		var ordinaryResult = (await ordinary.Content.ReadFromJsonAsync<Result<StudentGeneralDetailsDto>>(JsonOptions))!.Data!;
		ordinaryResult.FirstName.ShouldBe("Ordinary");
		ordinaryResult.AadhaarMasked.ShouldBeNull(); ordinaryResult.ApparId.ShouldBeNull();
		ordinaryResult.PennNo.ShouldBeNull(); ordinaryResult.UdiseStudentCode.ShouldBeNull(); ordinaryResult.RteStatus.ShouldBeNull();

		input.FirstName = "Denied";
		input.ApparId = "QA-APAAR-2";
		using var denied = await editor.PutAsJsonAsync(route, input, JsonOptions);
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await InTenantAsync(TenantId, services => services.GetRequiredService<IStudentRepository>().GetRegistrationAggregateAsync(studentId)))!
			.FirstName.ShouldBe("Ordinary");
		(await InTenantAsync(TenantId, services => services.GetRequiredService<IRepository<StudentIdentityCompliance, Guid>>()
			.GetAsync(row => row.StudentId == studentId))).ApaarId.ShouldBe("QA-APAAR-1");
		input.ApparId = null; input.AadharNo = "000000000002";
		(await editor.PutAsJsonAsync(route, input, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		input.AadharNo = null; input.ApparId = "QA-APAAR-2";

		using var sensitiveEditor = AsActor(actor, $"{viewPermissions},{ShikshaMitraSubmodulePermissions.Students.IdentityCompliance.ManageSensitive}");
		input.FirstName = "Authorized";
		input.PanNo = "QA-PAN-1";
		using var changed = await sensitiveEditor.PutAsJsonAsync(route, input, JsonOptions);
		changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
		stored = await InTenantAsync(TenantId, services => services.GetRequiredService<IRepository<StudentIdentityCompliance, Guid>>()
			.GetAsync(row => row.StudentId == studentId));
		stored.ApaarId.ShouldBe("QA-APAAR-2"); stored.ApaarVerificationStatus.ShouldBe(IdentityVerificationStatus.Pending);
		stored.ApaarConsentStatus.ShouldBe(ConsentStatus.Granted); stored.ApaarConsentDate.ShouldBe(consentDate);
		stored.AadhaarVerificationStatus.ShouldBe(IdentityVerificationStatus.Verified);
		stored.PenNumber.ShouldBe("QA-PEN"); stored.UdiseStudentCode.ShouldBe("QA-UDISE"); stored.UdiseSyncStatus.ShouldBe(UdiseSyncStatus.Exported);
		stored.RteStatus.ShouldBeTrue(); stored.ScholarshipStatus.ShouldBe(ScholarshipStatus.Approved);
		stored.CasteCertificateNo.ShouldBe("QA-CERTIFICATE"); stored.CasteCertificateVerifiedStatus.ShouldBe(IdentityVerificationStatus.Verified);

		input.ApparId = null; input.PanNo = "";
		using var finalOrdinary = await ordinaryEditor.PutAsJsonAsync(route, input, JsonOptions);
		finalOrdinary.StatusCode.ShouldBe(HttpStatusCode.OK, await finalOrdinary.Content.ReadAsStringAsync());
		(await finalOrdinary.Content.ReadFromJsonAsync<Result<StudentGeneralDetailsDto>>(JsonOptions))!.Data!.PanNo.ShouldBeNull();
		(await InTenantAsync(TenantId, services => services.GetRequiredService<IStudentRepository>().GetRegistrationAggregateAsync(studentId)))!
			.AdditionalDetail!.PanNo.ShouldBe("QA-PAN-1");
	}

	[Theory, TestTier(TestTraits.Tiers.Critical)]
	[InlineData("timetable", ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View)]
	[InlineData("subject-performance", ShikshaMitraSubmodulePermissions.Academics.Dashboard.View)]
	[InlineData("learning-tasks", ShikshaMitraSubmodulePermissions.Academics.HomeworkAndAssignment_LearningTasks.View)]
	[InlineData("exams", ShikshaMitraSubmodulePermissions.Academics.Examination_ScheduleExam.View)]
	public async Task Academic_profile_HTTP_requires_profile_and_exact_academic_grants(string section, string academicView)
	{
		var record = await CreateRecordAsync();
		var actor = await CreateActorAsync(scopeRecord: record);
		var route = $"/api/students/records/{record.StudentId}/academic/{section}?academicYearId={record.YearId}";

		using var studentOnly = AsActor(actor, DirectoryView);
		using var academicOnly = AsActor(actor, academicView);
		using var allowed = AsActor(actor, $"{DirectoryView},{academicView}");
		using var unscoped = AsActor(await CreateActorAsync(), $"{DirectoryView},{academicView}");
		(await studentOnly.GetAsync(route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await academicOnly.GetAsync(route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var scopedResult = await allowed.GetAsync(route);
		scopedResult.StatusCode.ShouldBe(HttpStatusCode.OK, await scopedResult.Content.ReadAsStringAsync());
		using var payload = JsonDocument.Parse(await scopedResult.Content.ReadAsStringAsync());
		payload.RootElement.GetProperty("data").GetProperty("studentId").GetGuid().ShouldBe(record.StudentId);
		payload.RootElement.GetProperty("data").GetProperty("academicYearId").GetGuid().ShouldBe(record.YearId);
		using var denied = await unscoped.GetAsync(route);
		denied.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await denied.Content.ReadAsStringAsync()).ShouldContain(UserScopeErrorCodes.AccessDenied);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Academic_profile_HTTP_uses_saved_enrollment_for_the_selected_historical_year()
	{
		var record = await CreateRecordAsync();
		var historicalYearId = await InTenantAsync(TenantId, async services =>
		{
			var year = await services.GetRequiredService<AcademicYearManager>()
				.CreateAsync($"History-{Guid.NewGuid():N}", new DateTime(2018, 6, 1), new DateTime(2019, 5, 31));
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
			var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "Historical English");
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);
			var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Historical stage");
			await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, true);
			var standard = await services.GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Historical class", 6, null);
			await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(standard, true);
			var division = await services.GetRequiredService<DivisionManager>().CreateAsync(standard.Id, "Historical A", 30);
			await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, true);
			var enrollment = StudentEnrollment.Create(Guid.NewGuid(), TenantId, record.StudentId, year.Id,
				standard.Id, division.Id, 12, admissionEffectiveDate: year.StartDate);
			enrollment.Deactivate(year.EndDate);
			await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertAsync(enrollment, true);
			var timetable = new Timetable(Guid.NewGuid(), TenantId, standard.Id, division.Id);
			timetable.AddSlot(new(Guid.NewGuid(), timetable.Id, TimetableDayOfWeek.Tuesday, 1,
				new TimeOnly(10, 0), new TimeOnly(10, 15), SlotType.Break));
			var subject = new Subject(Guid.NewGuid(), TenantId, "Historical mathematics", "#224466", medium.Id);
			await services.GetRequiredService<IRepository<Subject, Guid>>().InsertAsync(subject, true);
			var lesson = new TimetableSlot(Guid.NewGuid(), timetable.Id, TimetableDayOfWeek.Tuesday, 2,
				new TimeOnly(10, 15), new TimeOnly(11, 0), SlotType.Period);
			lesson.AddSubject(new(Guid.NewGuid(), lesson.Id, subject.Id));
			timetable.AddSlot(lesson);
			timetable.Publish();
			await services.GetRequiredService<ITimetableRepository>().InsertAsync(timetable, true);
			return year.Id;
		});
		var route = $"/api/students/records/{record.StudentId}/academic/timetable";
		const string grants = DirectoryView + "," + ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View;
		using var allowed = AsActor(await CreateActorAsync(tenantWide: true), grants);
		var stopwatch = System.Diagnostics.Stopwatch.StartNew();
		using var commands = new SelectCommandCapture("");
		using var historicalResponse = await allowed.GetAsync($"{route}?academicYearId={historicalYearId}");
		var selects = commands.Commands.ToArray();
		output.WriteLine($"Historical timetable HTTP: {stopwatch.Elapsed.TotalMilliseconds:F0} ms, {selects.Length} SELECT commands");
		historicalResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await historicalResponse.Content.ReadAsStringAsync());
		var historical = (await historicalResponse.Content.ReadFromJsonAsync<Result<StudentProfileTimetable>>(JsonOptions))!.Data!;
		historical.Availability.ShouldBe("available");
		historical.Periods.Count.ShouldBe(2);
		historical.Periods[0].Day.ShouldBe("Tuesday");
		historical.Periods[0].IsBreak.ShouldBeTrue();
		historical.Periods[1].SubjectName.ShouldBe("Historical mathematics");
		historical.Periods[1].SubjectColor.ShouldBe("#224466");
		var week = selects.Where(sql => sql.Contains("academic_Timetables", StringComparison.Ordinal)).ShouldHaveSingleItem();
		week.Contains("ConcurrencyStamp", StringComparison.Ordinal)
			.ShouldBeFalse($"the week should read a projection. Total SELECTs: {selects.Length}");

		using var currentResponse = await allowed.GetAsync($"{route}?academicYearId={record.YearId}");
		currentResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await currentResponse.Content.ReadAsStringAsync());
		var current = (await currentResponse.Content.ReadFromJsonAsync<Result<StudentProfileTimetable>>(JsonOptions))!.Data!;
		current.Availability.ShouldBe("noPublishedTimetable");
		current.Periods.ShouldBeEmpty();

		var restrictedActor = await CreateActorAsync(scopeRecord: record);
		using var currentClassOnly = AsActor(restrictedActor, grants);
		using var denied = await currentClassOnly.GetAsync($"{route}?academicYearId={historicalYearId}");
		denied.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await denied.Content.ReadAsStringAsync()).ShouldContain(UserScopeErrorCodes.AccessDenied);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Retired_records_policy_settings_routes_are_unavailable()
	{
		var actor = await CreateActorAsync(tenantWide: true);
		using var client = AsActor(actor, "Students.Records.Settings.View,Students.Records.Settings.Add");
		const string root = "/api/students/records/settings";
		(await client.GetAsync(root)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await client.GetAsync(root + "/roles")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await client.PutAsJsonAsync(root + "/draft", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await client.PostAsJsonAsync(root + "/preview", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
		(await client.PostAsJsonAsync(root + "/publish", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Theory, TestTier(TestTraits.Tiers.Critical)]
	[InlineData("changes/{id}/approve", "Students.Records.Changes.View")]
	[InlineData("transitions/{id}/apply", "Students.Records.Transitions.View")]
	[InlineData("guardian-access/reviews/{id}/resolve", "Students.Records.GuardianAccess.View")]
	[InlineData("ids/issue", "Students.Records.StudentICard.View")]
	[InlineData("ids/export", "Students.Records.StudentICard.View")]
	[InlineData("certificates/{id}/void", "Students.Records.Certificates.View")]
	[InlineData("reports", "Students.Records.Reports.View")]
	public async Task Records_HTTP_denies_exact_action_even_with_related_view_or_create_grants(string route, string permissions)
	{
		var actor = await CreateActorAsync(tenantWide: true);
		using var client = AsActor(actor, permissions);
		// Keep the document request valid so input validation cannot mask a missing action grant.
		object request = route == "certificates/{id}/void"
			? new StudentDocumentActionDto { Reason = "Authorization regression check" }
			: new { };
		using var response = await client.PostAsJsonAsync("/api/students/records/" + route.Replace("{id}", Guid.NewGuid().ToString()), request, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Records_HTTP_anonymous_and_ungranted_directory_requests_do_not_reach_records()
	{
		using var anonymous = CreateAnonymousClient();
		// The shared test checker otherwise grants every named permission even to an anonymous principal.
		anonymous.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "__none__");
		anonymous.DefaultRequestHeaders.Add("__tenant", TenantId.ToString());
		(await anonymous.GetAsync("/api/students/records/directory")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
		var actor = await CreateActorAsync(tenantWide: true);
		using var denied = AsActor(actor, "__none__");
		(await denied.GetAsync("/api/students/records/directory")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task App_access_HTTP_enforces_exact_actions_scope_and_stale_conflict()
	{
		const string view = ShikshaMitraSubmodulePermissions.Students.Records_AppAccess.View;
		const string add = ShikshaMitraSubmodulePermissions.Students.Records_AppAccess.Add;
		var record = await CreateRecordAsync();
		var actor = await CreateActorAsync(scopeRecord: record);
		var unscoped = await CreateActorAsync();
		await InTenantAsync(TenantId, async services =>
		{
			var userId = Guid.NewGuid();
			await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(new IdentityUser(userId,
				$"records-self-{userId:N}", $"{userId:N}@example.test", TenantId), true);
			await services.GetRequiredService<IRepository<StudentPortalAccountLink, Guid>>().InsertAsync(new StudentPortalAccountLink(
				Guid.NewGuid(), TenantId, record.StudentId, userId, "student", "self", actor), true);
			return true;
		});
		var route = $"/api/students/records/{record.StudentId}/app-access";
		using var studentListOnly = AsActor(actor, DirectoryView);
		using var viewOnly = AsActor(actor, view);
		using var addOnly = AsActor(actor, add);
		using var editor = AsActor(actor, $"{view},{add}");
		using var noScope = AsActor(unscoped, $"{view},{add}");
		(await studentListOnly.GetAsync(route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await addOnly.GetAsync(route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var denied = await noScope.GetAsync(route);
		denied.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		(await denied.Content.ReadAsStringAsync()).ShouldContain(UserScopeErrorCodes.AccessDenied);
		var viewDto = (await viewOnly.GetFromJsonAsync<Result<StudentRecordAppAccessDto>>(route, JsonOptions))!.Data!;
		var row = viewDto.Recipients.Single();
		row.CanUpdate.ShouldBeFalse();
		var command = new UpdateStudentRecordAppAccessDto { Enabled = false, Reason = "Pause mobile app", ConcurrencyStamp = row.ConcurrencyStamp };
		var target = $"{route}/{row.RecipientKey}";
		(await viewOnly.PutAsJsonAsync(target, command, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await addOnly.PutAsJsonAsync(target, command, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await editor.PutAsJsonAsync(target, new { command.Reason, command.ConcurrencyStamp }, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var changed = await editor.PutAsJsonAsync(target, command, JsonOptions);
		changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
		var updated = (await changed.Content.ReadFromJsonAsync<Result<StudentRecordAppAccessDto>>(JsonOptions))!.Data!;
		updated.Recipients.Single().Status.ShouldBe("off");
		updated.History.Count.ShouldBe(1);
		var stale = await editor.PutAsJsonAsync(target, command, JsonOptions);
		stale.StatusCode.ShouldBe(HttpStatusCode.Conflict, await stale.Content.ReadAsStringAsync());
		(await stale.Content.ReadAsStringAsync()).ShouldContain("Students:Records:AppAccessConflict");
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Records_HTTP_forged_admin_claim_cannot_bypass_absent_database_scope()
	{
		var record = await CreateRecordAsync();
		var reader = await CreateActorAsync(tenantWide: true); var noScope = await CreateActorAsync();
		using var allowed = AsActor(reader, DirectoryView); using var denied = AsActor(noScope, DirectoryView);
		var permitted = await DirectoryAsync(allowed, record.StudentId); permitted.TotalCount.ShouldBe(1);
		permitted.Items[0].Id.ShouldBe(record.StudentId);
		(await DirectoryAsync(denied, record.StudentId)).TotalCount.ShouldBe(0);
		using var profile = await denied.GetAsync($"/api/students/records/{record.StudentId}/profile");
		profile.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await profile.Content.ReadAsStringAsync());
		(await profile.Content.ReadAsStringAsync()).ShouldContain(UserScopeErrorCodes.AccessDenied);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Records_HTTP_disabled_identity_with_valid_principal_and_grants_is_unauthorized()
	{
		var actor = await CreateActorAsync(tenantWide: true, active: false);
		using var client = AsActor(actor, DirectoryView + ",Students.Records.StudentICard.View,Students.Records.Reports.View");
		foreach (var route in new[] { "directory", "ids/templates", "reports" })
		{
			using var response = await client.GetAsync("/api/students/records/" + route);
			response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, await response.Content.ReadAsStringAsync());
		}
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Records_HTTP_foreign_tenant_profile_and_directory_do_not_disclose_local_student()
	{
		var record = await CreateRecordAsync();
		var foreignTenant = await InTenantAsync(TenantId, async services =>
		{
			var tenant = await services.GetRequiredService<TenantManager>().CreateAsync($"RecordsHttp-{Guid.NewGuid():N}");
			await services.GetRequiredService<ITenantRepository>().InsertAsync(tenant, true); return tenant.Id;
		});
		var actor = await CreateActorAsync(tenantId: foreignTenant, tenantWide: true);
		using var foreign = AsActor(actor, DirectoryView, foreignTenant);
		(await DirectoryAsync(foreign, record.StudentId)).TotalCount.ShouldBe(0);
		using var profile = await foreign.GetAsync($"/api/students/records/{record.StudentId}/profile");
		profile.StatusCode.ShouldBe(HttpStatusCode.NotFound, await profile.Content.ReadAsStringAsync());
		(await profile.Content.ReadAsStringAsync()).ShouldNotContain(record.Name);
		using var foreignAcademic = AsActor(actor,
			DirectoryView + "," + ShikshaMitraSubmodulePermissions.Academics.Timetable_TimetableManagement.View, foreignTenant);
		using var timetable = await foreignAcademic.GetAsync($"/api/students/records/{record.StudentId}/academic/timetable?academicYearId={record.YearId}");
		timetable.StatusCode.ShouldBe(HttpStatusCode.NotFound, await timetable.Content.ReadAsStringAsync());
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Records_HTTP_profile_reports_saved_photo_presence_and_missing_photo_still_returns_not_found()
	{
		var record = await CreateRecordAsync();
		var actor = await CreateActorAsync(scopeRecord: record);
		using var client = AsActor(actor, DirectoryView);
		var route = $"/api/students/records/{record.StudentId}";
		using var emptyProfile = await client.GetAsync(route + "/profile");
		emptyProfile.StatusCode.ShouldBe(HttpStatusCode.OK, await emptyProfile.Content.ReadAsStringAsync());
		(await emptyProfile.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("data").GetProperty("hasPhoto").GetBoolean().ShouldBeFalse();
		using var missingPhoto = await client.GetAsync(route + "/photo");
		missingPhoto.StatusCode.ShouldBe(HttpStatusCode.NotFound);

		await InTenantAsync(TenantId, async services =>
		{
			var repository = services.GetRequiredService<IStudentRepository>();
			var student = await repository.GetInquiryForUpdateAsync(record.StudentId);
			student.ShouldNotBeNull().SetPhotoBlobName($"test-photos/{record.StudentId}.jpg");
			await repository.UpdateAsync(student, autoSave: true);
			return true;
		});
		using var savedProfile = await client.GetAsync(route + "/profile");
		savedProfile.StatusCode.ShouldBe(HttpStatusCode.OK, await savedProfile.Content.ReadAsStringAsync());
		(await savedProfile.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("data").GetProperty("hasPhoto").GetBoolean().ShouldBeTrue();
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Records_HTTP_division_change_returns_only_same_class_options_and_refuses_a_different_class()
	{
		var record = await CreateRecordAsync(); var actor = await CreateActorAsync(scopeRecord: record);
		await InTenantAsync(TenantId, async services =>
		{
			var assignments = await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().GetListAsync(x => x.UserId == actor);
			assignments.Count.ShouldBe(1); assignments[0].StandardId.ShouldBe(record.StandardId); assignments[0].AcademicYearId.ShouldBe(record.YearId);
			assignments[0].EducationBoardId.ShouldBe(Factory.SeededBoardId); assignments[0].EducationMediumStageId.ShouldBe(Factory.SeededMediumStageId);
			var users = services.GetRequiredService<IdentityUserManager>(); (await users.GetRolesAsync((await users.FindByIdAsync(actor.ToString()))!)).ShouldBeEmpty(); return true;
		});
		using var client = AsActor(actor, DirectoryView + ",Students.Records.Changes.View,Students.Records.Changes.Add");
		using var profile = await client.GetAsync($"/api/students/records/{record.StudentId}/profile");
		profile.StatusCode.ShouldBe(HttpStatusCode.OK, await profile.Content.ReadAsStringAsync());
		var allowedDivision = await CreateDivisionAsync(record.StandardId);
		var route = $"/api/students/records/changes/students/{record.StudentId}/division-change";
		using var response = await client.GetAsync(route);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var options = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		options.GetProperty("divisionId").GetGuid().ShouldBe(record.DivisionId);
		options.GetProperty("rollNumber").GetInt32().ShouldBe(12);
		var divisionIds = options.GetProperty("divisions").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToArray();
		divisionIds.ShouldContain(allowedDivision);
		divisionIds.ShouldNotContain(record.DivisionId);
		divisionIds.ShouldNotContain(record.TargetDivisionId);
		var key = Guid.NewGuid().ToString("N");
		using var rejected = await client.PostAsJsonAsync(route, new
		{
			DivisionId = record.TargetDivisionId, ClientKey = key, Reason = "Target class must remain within staff scope",
			ExpectedSnapshot = options.GetProperty("snapshot").GetString()
		}, JsonOptions);
		rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await rejected.Content.ReadAsStringAsync());
		(await rejected.Content.ReadAsStringAsync()).ShouldContain("Students:Records:DivisionChangeTargetInvalid");
		await InTenantAsync(TenantId, async services =>
		{
			(await services.GetRequiredService<IRepository<StudentRecordChange, Guid>>().CountAsync(c => c.StudentId == record.StudentId && c.ClientKey == key)).ShouldBe(0);
			await AssertUnchangedClassAsync(services, record); return true;
		});
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Records_HTTP_GR_review_reopens_the_pending_request_and_filters_before_paging()
	{
		const string route = "/api/students/records/changes";
		const string view = ShikshaMitraSubmodulePermissions.Students.Records_Changes.View;
		const string grants = view + "," + ShikshaMitraSubmodulePermissions.Students.Records_Changes.Add;
		var record = await CreateRecordAsync();
		var requesterId = await CreateActorAsync(scopeRecord: record);
		var reviewerId = await CreateActorAsync(scopeRecord: record);
		await InTenantAsync(TenantId, async services =>
		{
			var users = services.GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync((await users.FindByIdAsync(reviewerId.ToString()))!, "admin")).Succeeded.ShouldBeTrue();
			return true;
		});

		using var requester = AsActor(requesterId, grants);
		using var reviewer = AsActor(reviewerId, grants);
		using var viewOnly = AsActor(reviewerId, view);
		using var denied = AsActor(reviewerId, DirectoryView);
		using var preview = await requester.GetAsync($"{route}/students/{record.StudentId}/snapshot/gr-number");
		preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
		var snapshot = (await preview.Content.ReadFromJsonAsync<StudentRecordSectionSnapshotDto>(JsonOptions))!;
		var grNumber = $"GR-{Guid.NewGuid():N}";
		using var submitted = await requester.PostAsJsonAsync(route, new CreateStudentRecordChangeDto
		{
			StudentId = record.StudentId, Section = "gr-number", ClientKey = Guid.NewGuid().ToString("N"),
			ExpectedSnapshot = snapshot.Snapshot, Reason = "Assign missing GR number from the verified register",
			Payload = JsonSerializer.SerializeToElement(new { mode = "manual", grNumber, registerReference = "Register page 42" })
		}, JsonOptions);
		submitted.StatusCode.ShouldBe(HttpStatusCode.OK, await submitted.Content.ReadAsStringAsync());
		var pending = (await submitted.Content.ReadFromJsonAsync<StudentRecordChangeDto>(JsonOptions))!;
		pending.Status.ShouldBe("Pending");
		pending.CanApprove.ShouldBeFalse();
		pending.CanCancel.ShouldBeTrue();

		var familyYearId = await InTenantAsync(TenantId, async services =>
		{
			var familyYear = await services.GetRequiredService<AcademicYearManager>()
				.CreateAsync($"Family review {Guid.NewGuid():N}", new DateTime(2018, 6, 1), new DateTime(2019, 5, 31));
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(familyYear, true);
			var changes = services.GetRequiredService<IRepository<StudentRecordChange, Guid>>();
			var now = DateTimeOffset.UtcNow;
			StudentRecordChange NewChange(string section, string action, int approvals, DateTimeOffset effectiveAt,
				string before = "{}", string proposed = "{}") =>
				new(Guid.NewGuid(), TenantId, record.StudentId, section == "family" ? familyYear.Id : record.YearId, requesterId, section, action,
					Guid.NewGuid().ToString("N"), "Existing record history", before, proposed, "{}", null,
					approvals == 0 ? "[]" : "[{\"roleNames\":[\"admin\"]}]", approvals, effectiveAt);
			var completed = NewChange("gr-number", "Correction", 0, now);
			completed.Apply(now);
			await changes.InsertAsync(completed, true);
			var scheduled = NewChange("family", "Guardian", 0, now.AddDays(2),
				"""{"fatherDetails":{"email":"FATHER@example.test","contactNo":"1111111111"}}""",
				"""{"fatherDetails":{"email":"father@example.test","contactNo":"2222222222"}}""");
			scheduled.Schedule();
			await changes.InsertAsync(scheduled, true);
			await changes.InsertAsync(NewChange("family", "Guardian", 1, now,
				"""{"fatherDetails":null,"motherDetails":{"email":"old@example.test"}}""",
				"""{"fatherDetails":{"email":"new@example.test"},"motherDetails":null}"""), true);
			await changes.InsertAsync(NewChange("family", "Guardian", 0, now), true);

			var policy = StudentRecordsPolicy.Starter();
			policy.Access.Masks.Add(new() { FieldGroup = "Guardian", AllowedRoleNames = ["admin"] });
			var configuration = new StudentRecordsConfiguration(Guid.NewGuid(), TenantId, familyYear.Id, policy.ToJson());
			var configurations = services.GetRequiredService<IRepository<StudentRecordsConfiguration, Guid>>();
			await configurations.InsertAsync(configuration, true);
			var version = new StudentRecordsPolicyVersion(Guid.NewGuid(), TenantId, configuration.Id, familyYear.Id, 1, policy.ToJson());
			await services.GetRequiredService<IRepository<StudentRecordsPolicyVersion, Guid>>().InsertAsync(version, true);
			configuration.Publish(version.Id);
			await configurations.UpdateAsync(configuration, true);
			return familyYear.Id;
		});

		var filteredRoute = $"{route}?studentId={record.StudentId}&section=gr-number&inProgressOnly=true&maxResultCount=1";
		using var deniedList = await denied.GetAsync(filteredRoute);
		deniedList.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var matching = (await reviewer.GetFromJsonAsync<PagedResultDto<StudentRecordChangeDto>>(filteredRoute, JsonOptions))!;
		matching.TotalCount.ShouldBe(1);
		matching.Items.ShouldHaveSingleItem().Id.ShouldBe(pending.Id);
		matching.Items[0].CanApprove.ShouldBeTrue();
		var familyRoute = $"{route}?studentId={record.StudentId}&section=family&inProgressOnly=true";
		using var familyResponse = await viewOnly.GetAsync(familyRoute);
		familyResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await familyResponse.Content.ReadAsStringAsync());
		var familyJson = await familyResponse.Content.ReadAsStringAsync();
		familyJson.ShouldNotContain("example.test");
		var family = JsonSerializer.Deserialize<PagedResultDto<StudentRecordChangeDto>>(familyJson, JsonOptions)!;
		family.Items.Select(x => x.Status).ShouldBe(["Approved", "Pending", "Scheduled"], ignoreOrder: true);
		family.Items.Single(x => x.Status == "Pending").FamilyEmailRelationships.ShouldBe(["father", "mother"]);
		family.Items.Single(x => x.Status == "Scheduled").FamilyEmailRelationships!.ShouldBeEmpty();
		using var unscopedFamily = await viewOnly.GetAsync($"{route}?academicYearId={familyYearId}&section=family&inProgressOnly=true");
		unscopedFamily.StatusCode.ShouldBe(HttpStatusCode.OK);
		var unscopedJson = await unscopedFamily.Content.ReadAsStringAsync();
		unscopedJson.ShouldNotContain("familyEmailRelationships");
		JsonSerializer.Deserialize<PagedResultDto<StudentRecordChangeDto>>(unscopedJson, JsonOptions)!.Items.Count.ShouldBe(3);
		using var maskedFamily = await requester.GetAsync(familyRoute);
		maskedFamily.StatusCode.ShouldBe(HttpStatusCode.OK);
		var maskedJson = await maskedFamily.Content.ReadAsStringAsync();
		maskedJson.ShouldNotContain("familyEmailRelationships");
		var masked = JsonSerializer.Deserialize<PagedResultDto<StudentRecordChangeDto>>(maskedJson, JsonOptions)!;
		masked.Items.Count.ShouldBe(3);
		masked.Items.ShouldAllBe(x => x.PayloadMasked);

		var reopened = (await reviewer.GetFromJsonAsync<StudentRecordChangeDto>($"{route}/{pending.Id}", JsonOptions))!;
		reopened.CanApprove.ShouldBeTrue();
		reopened.Proposed!.Value.GetProperty("grNumber").GetString().ShouldBe(grNumber);
		var decision = new StudentRecordDecisionDto { Reason = "Verified register page 42", ConcurrencyStamp = reopened.ConcurrencyStamp };
		using var forbiddenApproval = await viewOnly.PostAsJsonAsync($"{route}/{pending.Id}/approve", decision, JsonOptions);
		forbiddenApproval.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var selfApproval = await requester.PostAsJsonAsync($"{route}/{pending.Id}/approve", decision, JsonOptions);
		(await selfApproval.Content.ReadAsStringAsync()).ShouldContain("Students:Records:ApproverRequired");
		using var approved = await reviewer.PostAsJsonAsync($"{route}/{pending.Id}/approve", decision, JsonOptions);
		approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
		var applied = (await approved.Content.ReadFromJsonAsync<StudentRecordChangeDto>(JsonOptions))!;
		applied.Id.ShouldBe(pending.Id);
		applied.Status.ShouldBe("Applied");
		applied.Decisions.ShouldHaveSingleItem().ActorId.ShouldBe(reviewerId);
		var remaining = (await reviewer.GetFromJsonAsync<PagedResultDto<StudentRecordChangeDto>>(filteredRoute, JsonOptions))!;
		remaining.TotalCount.ShouldBe(0);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Records_HTTP_family_email_approval_updates_profile_details_and_retains_history()
	{
		const string changes = "/api/students/records/changes";
		const string grants = DirectoryView + ",Students.Records.Changes.View,Students.Records.Changes.Add";
		const string email = "approved-father@example.test";
		const string reason = "Add the missing email for the main school contact";
		var record = await CreateRecordAsync(new ParentGuardianDetails("Saved Father", null, null, null, "9000000002",
			null, null, null, null, null, null, null, null));
		var requesterId = await CreateActorAsync(scopeRecord: record);
		var reviewerId = await CreateActorAsync(scopeRecord: record);
		await InTenantAsync(TenantId, async services =>
		{
			var users = services.GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync((await users.FindByIdAsync(reviewerId.ToString()))!, "admin")).Succeeded.ShouldBeTrue();
			return true;
		});

		using var requester = AsActor(requesterId, grants);
		using var reviewer = AsActor(reviewerId, grants);
		var detailsUrl = $"/api/students/records/{record.StudentId}/details?academicYearId={record.YearId}";
		async Task<string?> ReadMainContactEmailAsync()
		{
			var details = (await requester.GetFromJsonAsync<Result<StudentRecordDetailsDto>>(detailsUrl, JsonOptions))!.Data!;
			var family = details.StructuredSections.Single(section => section.Section == "family").Data!.Value;
			family.GetProperty("mainContactRelationship").GetString().ShouldBe("father");
			return family.GetProperty("fatherDetails").GetProperty("email").GetString();
		}
		(await ReadMainContactEmailAsync()).ShouldBeNullOrEmpty();
		var snapshot = (await requester.GetFromJsonAsync<StudentRecordSectionSnapshotDto>(
			$"{changes}/students/{record.StudentId}/snapshot/family", JsonOptions))!;
		var payload = JsonNode.Parse(snapshot.Data.GetRawText())!.AsObject();
		payload["fatherDetails"]!["email"] = email;
		using var submitted = await requester.PostAsJsonAsync(changes, new CreateStudentRecordChangeDto
		{
			StudentId = record.StudentId, Section = "family", ClientKey = Guid.NewGuid().ToString("N"),
			ExpectedSnapshot = snapshot.Snapshot, Reason = reason, Payload = JsonSerializer.SerializeToElement(payload)
		}, JsonOptions);
		submitted.StatusCode.ShouldBe(HttpStatusCode.OK, await submitted.Content.ReadAsStringAsync());
		var pending = (await submitted.Content.ReadFromJsonAsync<StudentRecordChangeDto>(JsonOptions))!;
		pending.Status.ShouldBe("Pending");
		pending.CanApprove.ShouldBeFalse();
		(await ReadMainContactEmailAsync()).ShouldBeNullOrEmpty();

		var reopened = (await reviewer.GetFromJsonAsync<StudentRecordChangeDto>($"{changes}/{pending.Id}", JsonOptions))!;
		reopened.CanApprove.ShouldBeTrue();
		using var approved = await reviewer.PostAsJsonAsync($"{changes}/{pending.Id}/approve", new StudentRecordDecisionDto
		{
			ConcurrencyStamp = reopened.ConcurrencyStamp, Reason = "Verified the email correction"
		}, JsonOptions);
		approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
		(await ReadMainContactEmailAsync()).ShouldBe(email);

		var history = (await requester.GetFromJsonAsync<PagedResultDto<StudentRecordChangeDto>>(
			$"{changes}?studentId={record.StudentId}&section=family", JsonOptions))!;
		var entry = history.Items.ShouldHaveSingleItem();
		entry.Id.ShouldBe(pending.Id);
		entry.Status.ShouldBe("Applied");
		entry.Reason.ShouldBe(reason);
		var audit = (await requester.GetFromJsonAsync<StudentRecordChangeDto>($"{changes}/{entry.Id}", JsonOptions))!;
		audit.Decisions.ShouldHaveSingleItem().ActorId.ShouldBe(reviewerId);
		audit.Before!.Value.GetProperty("fatherDetails").GetProperty("email").GetString().ShouldBeNullOrEmpty();
		audit.Proposed!.Value.GetProperty("fatherDetails").GetProperty("email").GetString().ShouldBe(email);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Records_HTTP_placement_snapshot_and_generic_creates_are_retired_for_authorized_staff()
	{
		var record = await CreateRecordAsync();
		var actor = await CreateActorAsync(tenantWide: true);
		using var client = AsActor(actor, "Students.Records.Changes.View,Students.Records.Changes.Add");
		using var snapshot = await client.GetAsync($"/api/students/records/changes/students/{record.StudentId}/snapshot/placement");
		snapshot.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await snapshot.Content.ReadAsStringAsync());
		(await snapshot.Content.ReadAsStringAsync()).ShouldContain("Students:Records:PlacementChangeRetired");
		var input = new CreateStudentRecordChangeDto
		{
			StudentId = record.StudentId, Section = "placement", ClientKey = Guid.NewGuid().ToString("N"), Reason = "Legacy edit",
			ExpectedSnapshot = "legacy-snapshot", Payload = JsonSerializer.SerializeToElement(new { DivisionId = record.TargetDivisionId })
		};
		foreach (var originalChangeId in new Guid?[] { null, Guid.NewGuid() })
		{
			input.CorrectsChangeId = originalChangeId;
			using var rejected = await client.PostAsJsonAsync("/api/students/records/changes", input, JsonOptions);
			rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await rejected.Content.ReadAsStringAsync());
			(await rejected.Content.ReadAsStringAsync()).ShouldContain("Students:Records:PlacementChangeRetired");
		}
	}

	[Theory, TestTier(TestTraits.Tiers.Critical)]
	[InlineData("occupied-roll", "Students:Records:DivisionChangeRollConflict")]
	[InlineData("reserved-roll", "Students:Records:DivisionChangeRollConflict")]
	[InlineData("full", "Students:Records:DivisionChangeDivisionFull")]
	public async Task Records_HTTP_division_change_rejects_unavailable_targets_before_creating_a_request(string constraint, string code)
	{
		var record = await CreateRecordAsync();
		var other = await CreateRecordAsync();
		var targetDivision = await CreateDivisionAsync(record.StandardId, constraint == "full" ? 1 : 30);
		await InTenantAsync(TenantId, async services =>
		{
			if (constraint == "reserved-roll")
			{
				var placement = new StudentRecordPlacementPayload { AcademicYearId = record.YearId, StandardId = record.StandardId, DivisionId = targetDivision, RollNumber = 12 };
				var reservation = new StudentRecordChange(Guid.NewGuid(), TenantId, other.StudentId, record.YearId, Guid.Parse(TestAuthHandler.TestUserId),
					"placement", "Placement", Guid.NewGuid().ToString("N"), "Pending roll assignment", "{}", JsonSerializer.Serialize(placement, StudentRecordPayloadService.JsonOptions), StudentRecordsPolicy.Starter().ToJson(), null, "[]", 1, DateTimeOffset.UtcNow);
				reservation.ExtraProperties["Origin"] = StudentRecordChangeAppService.RollNumberChangeOrigin;
				await services.GetRequiredService<IRepository<StudentRecordChange, Guid>>().InsertAsync(reservation, true);
			}
			else
			{
				var repository = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
				var enrollment = await repository.GetAsync(e => e.StudentId == other.StudentId && e.AcademicYearId == other.YearId);
				enrollment.ChangePlacement(record.StandardId, targetDivision, constraint == "occupied-roll" ? 12 : 1);
				await repository.UpdateAsync(enrollment, true);
			}
			return true;
		});
		var actor = await CreateActorAsync(scopeRecord: record);
		using var client = AsActor(actor, "Students.Records.Changes.View,Students.Records.Changes.Add");
		var route = $"/api/students/records/changes/students/{record.StudentId}/division-change";
		var options = await client.GetFromJsonAsync<JsonElement>(route, JsonOptions);
		var key = Guid.NewGuid().ToString("N");
		using var rejected = await client.PostAsJsonAsync(route, new
		{
			DivisionId = targetDivision, ClientKey = key, Reason = "Balance the class divisions", ExpectedSnapshot = options.GetProperty("snapshot").GetString()
		}, JsonOptions);
		rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await rejected.Content.ReadAsStringAsync());
		(await rejected.Content.ReadAsStringAsync()).ShouldContain(code);
		await InTenantAsync(TenantId, async services =>
		{
			(await services.GetRequiredService<IRepository<StudentRecordChange, Guid>>().CountAsync(c => c.StudentId == record.StudentId && c.ClientKey == key)).ShouldBe(0);
			var enrollment = await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().GetAsync(e => e.StudentId == record.StudentId && e.AcademicYearId == record.YearId);
			enrollment.DivisionId.ShouldBe(record.DivisionId);
			enrollment.RollNumber.ShouldBe(12);
			return true;
		});
	}

	[Theory, TestTier(TestTraits.Tiers.Critical)]
	[InlineData("Students.Records.Changes.View")]
	[InlineData("Students.Records.Changes.Add")]
	[InlineData("Students.Records.Changes.View,Students.Records.Changes.Add")]
	public async Task Records_HTTP_roll_correction_requires_both_grants_and_student_scope(string permissions)
	{
		var record = await CreateRecordAsync();
		var hasBoth = permissions.Contains(',');
		var actor = await CreateActorAsync(scopeRecord: hasBoth ? null : record);
		using var client = AsActor(actor, permissions);
		using var response = await client.PostAsJsonAsync($"/api/students/records/changes/students/{record.StudentId}/roll-number-change", new
		{
			AcademicYearId = record.YearId, record.StandardId, record.DivisionId, ExpectedRollNumber = 12, RollNumber = 21,
			ClientKey = Guid.NewGuid().ToString("N"), Reason = "Correct roll number"
		}, JsonOptions);
		var body = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(hasBoth ? HttpStatusCode.BadRequest : HttpStatusCode.Forbidden, body);
		if (hasBoth) body.ShouldContain(UserScopeErrorCodes.AccessDenied);
	}

	[Theory, TestTier(TestTraits.Tiers.Critical)]
	[InlineData("Students.Records.Changes.View")]
	[InlineData("Students.Records.Changes.Add")]
	public async Task Records_HTTP_division_change_requires_both_grants(string permission)
	{
		var record = await CreateRecordAsync();
		var actor = await CreateActorAsync(tenantWide: true);
		using var client = AsActor(actor, permission);
		var route = $"/api/students/records/changes/students/{record.StudentId}/division-change";
		using var read = await client.GetAsync(route);
		read.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await read.Content.ReadAsStringAsync());
		using var submit = await client.PostAsJsonAsync(route, new
		{
			DivisionId = record.TargetDivisionId, ClientKey = Guid.NewGuid().ToString("N"), Reason = "Authorization check", ExpectedSnapshot = "test-snapshot"
		}, JsonOptions);
		submit.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await submit.Content.ReadAsStringAsync());
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Stale_school_exit_HTTP_list_detail_summary_and_cancellation_survive_legacy_promotion()
	{
		const string route = "/api/students/records/transitions";
		var record = await CreateRecordAsync();
		var actor = await CreateActorAsync(tenantWide: true);
		var exitId = await InTenantAsync(TenantId, async services =>
		{
			var students = services.GetRequiredService<IStudentRepository>();
			var student = (await students.GetRegistrationAggregateAsync(record.StudentId))!;
			var enrollments = services.GetRequiredService<IRepository<StudentEnrollment, Guid>>();
			var source = await enrollments.GetAsync(x => x.StudentId == student.Id && x.AcademicYearId == record.YearId);
			var policy = StudentRecordsPolicy.Starter(); policy.Changes["Status"].Mode = "Approval";
			var date = AdmissionCycleWindowEvaluator.GetInstitutionDate(DateTime.UtcNow);
			var batch = new StudentRecordTransitionBatch(Guid.NewGuid(), TenantId, record.YearId, Guid.NewGuid().ToString("N"), "{}", "[]");
			await services.GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>().InsertAsync(batch, true);
			var command = new StudentRecordTransitionInput { StudentId = student.Id, Outcome = "Withdraw", Reason = "Original exit request", EffectiveDate = date };
			var exit = new StudentRecordTransition(Guid.NewGuid(), TenantId, batch.Id, student.Id, record.YearId, source.Id,
				command.Outcome, command.Reason, date, JsonSerializer.Serialize(command), StudentRecordTransitionReadinessService.Capture(student, source),
				null, policy.ToJson(), JsonSerializer.Serialize(policy.Changes["Status"]), actor, 1);
			await services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>().InsertAsync(exit, true);
			// Historical inconsistent state from before the promotion guard was introduced.
			var years = services.GetRequiredService<IRepository<AcademicYear, Guid>>();
			var year = await CreateNextYearAsync(services, "Exit PG " + Guid.NewGuid().ToString("N"));
			await years.InsertAsync(year, true);
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
			var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "Exit English");
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);
			var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Exit Primary");
			await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, true);
			var standard = await services.GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Promoted class", 6, null);
			await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(standard, true);
			var division = await services.GetRequiredService<DivisionManager>().CreateAsync(standard.Id, "A", 30);
			await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, true);
			source.Deactivate(date); await enrollments.UpdateAsync(source);
			await enrollments.InsertAsync(StudentEnrollment.Create(Guid.NewGuid(), TenantId, student.Id, year.Id, standard.Id, division.Id, 4));
			student.UpdateAcademicPlacement(year.Id, board.Id, medium.Id, stage.Id, standard.Id, division.Id);
			student.AssignRollNo(4); await students.UpdateAsync(student, true);
			return exit.Id;
		});
		using var client = AsActor(actor, $"{DirectoryView},{ShikshaMitraSubmodulePermissions.Students.Records_Transitions.View},{ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Add}");
		using var listResponse = await client.GetAsync($"{route}?studentId={record.StudentId}");
		listResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await listResponse.Content.ReadAsStringAsync());
		var row = (await listResponse.Content.ReadFromJsonAsync<Result<PagedResultDto<StudentRecordTransitionDto>>>(JsonOptions))!.Data!.Items.Single(x => x.Id == exitId);
		row.ReadinessIssues.Single().Code.ShouldBe("Students:Records:InvalidTransitionYear"); row.CanCancel.ShouldBeTrue();
		using var detailResponse = await client.GetAsync($"{route}/{exitId}");
		detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await detailResponse.Content.ReadAsStringAsync());
		var detail = (await detailResponse.Content.ReadFromJsonAsync<Result<StudentRecordTransitionDto>>(JsonOptions))!.Data!;
		detail.LastError.ShouldBe(row.LastError); detail.CanCancel.ShouldBeTrue();
		using var summaryResponse = await client.GetAsync($"{route}/school-exit-summary?studentId={record.StudentId}&academicYearId={record.YearId}&outcome=Withdraw");
		summaryResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await summaryResponse.Content.ReadAsStringAsync());
		var summary = (await summaryResponse.Content.ReadFromJsonAsync<Result<StudentSchoolExitSummaryDto>>(JsonOptions))!.Data!;
		summary.CanSubmit.ShouldBeFalse(); summary.Fees.Status.ShouldBe("Unavailable");
		using var cancelled = await client.PostAsJsonAsync($"{route}/{exitId}/cancel", new StudentRecordTransitionDecisionDto
		{
			ConcurrencyStamp = detail.ConcurrencyStamp, Remarks = "Outdated request after legacy promotion"
		}, JsonOptions);
		cancelled.StatusCode.ShouldBe(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
		(await cancelled.Content.ReadFromJsonAsync<Result<StudentRecordTransitionDto>>(JsonOptions))!.Data!.Status.ShouldBe("Cancelled");
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Records_retired_transition_creation_routes_cannot_start_new_work()
	{
		const string route = "/api/students/records/transitions";
		var record = await CreateRecordAsync();
		var actor = await CreateActorAsync(scopeRecord: record);
		using var client = AsActor(actor, string.Join(',', DirectoryView,
			ShikshaMitraSubmodulePermissions.Students.Records_Transitions.View,
			ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Add));
		foreach (var outcome in new[] { "Promote", "Repeat", "Hold", "Return" })
		{
			var input = new StudentRecordTransitionBatchInput { AcademicYearId = record.YearId, IdempotencyKey = Guid.NewGuid().ToString("N"),
				Items = [new() { StudentId = record.StudentId, Outcome = outcome, EffectiveDate = DateTime.UtcNow.Date, Reason = "Retired transition check" }] };
			using var preview = await client.PostAsJsonAsync($"{route}/preview", input, JsonOptions);
			preview.IsSuccessStatusCode.ShouldBeFalse(await preview.Content.ReadAsStringAsync());
			using var submitted = await client.PostAsJsonAsync($"{route}/batches", input, JsonOptions);
			submitted.IsSuccessStatusCode.ShouldBeFalse(await submitted.Content.ReadAsStringAsync());
		}
		using var options = await client.GetAsync($"{route}/options");
		options.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		using var returning = await client.PostAsJsonAsync($"{route}/returns", new { studentId = record.StudentId }, JsonOptions);
		returning.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
		using var returnPreview = await client.PostAsJsonAsync($"{route}/returns/preview", new { studentId = record.StudentId }, JsonOptions);
		returnPreview.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
		await InTenantAsync(TenantId, async services =>
		{
			var repository = services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>();
			(await repository.CountAsync(item => item.StudentId == record.StudentId)).ShouldBe(0);
			return true;
		});
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task School_exit_HTTP_Records_staff_without_Finance_grants_can_submit_and_reload_the_selected_date()
	{
		const string route = "/api/students/records/transitions";
		var record = await CreateRecordAsync();
		var actor = await CreateActorAsync(scopeRecord: record);
		var permissions = string.Join(',', DirectoryView,
			ShikshaMitraSubmodulePermissions.Students.Records_Transitions.View,
			ShikshaMitraSubmodulePermissions.Students.Records_Transitions.Add);
		using var client = AsActor(actor, permissions);
		client.DefaultRequestHeaders.Remove(TestAuthHandler.TestRolesHeader);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "RecordsStaff");
		var date = AdmissionCycleWindowEvaluator.GetInstitutionDate(DateTime.UtcNow);
		var selectedDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		using var summary = await client.GetAsync($"{route}/school-exit-summary?studentId={record.StudentId}&academicYearId={record.YearId}&outcome=Withdraw&effectiveDate={selectedDate}");
		summary.StatusCode.ShouldBe(HttpStatusCode.OK, await summary.Content.ReadAsStringAsync());
		var clearance = (await summary.Content.ReadFromJsonAsync<Result<StudentSchoolExitSummaryDto>>(JsonOptions))!.Data!;
		clearance.CanSubmit.ShouldBeTrue();
		clearance.Fees.Status.ShouldBe("Restricted");
		clearance.Fees.OutstandingAmount.ShouldBeNull();

		var item = new JsonObject
		{
			["studentId"] = record.StudentId,
			["outcome"] = "Withdraw",
			["effectiveDate"] = selectedDate,
			["reason"] = "Verify selected school exit date"
		};
		var input = new JsonObject
		{
			["academicYearId"] = record.YearId,
			["idempotencyKey"] = Guid.NewGuid().ToString("N"),
			["items"] = new JsonArray(item)
		};
		using var previewResponse = await client.PostAsJsonAsync($"{route}/preview", input, JsonOptions);
		previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await previewResponse.Content.ReadAsStringAsync());
		var preview = (await previewResponse.Content.ReadFromJsonAsync<Result<StudentRecordTransitionPreviewDto>>(JsonOptions))!.Data!;
		preview.CanSubmit.ShouldBeTrue(await previewResponse.Content.ReadAsStringAsync());
		var row = preview.Items.Single();
		row.Ready.ShouldBeTrue();
		row.Proration.ShouldBeNull();
		item["studentConcurrencyStamp"] = row.StudentConcurrencyStamp;
		item["enrollmentConcurrencyStamp"] = row.EnrollmentConcurrencyStamp;

		using var submitted = await client.PostAsJsonAsync($"{route}/batches", input, JsonOptions);
		submitted.StatusCode.ShouldBe(HttpStatusCode.OK, await submitted.Content.ReadAsStringAsync());
		var result = (await submitted.Content.ReadFromJsonAsync<Result<StudentRecordTransitionBatchResultDto>>(JsonOptions))!.Data!;
		result.Exceptions.ShouldBeEmpty();
		var exit = result.Items.Single();
		exit.Status.ShouldBe("Submitted");
		exit.EffectiveDate.ShouldBe(date);

		using var reloaded = await client.GetAsync($"{route}/{exit.Id}");
		reloaded.StatusCode.ShouldBe(HttpStatusCode.OK, await reloaded.Content.ReadAsStringAsync());
		var saved = (await reloaded.Content.ReadFromJsonAsync<Result<StudentRecordTransitionDto>>(JsonOptions))!.Data!;
		saved.EffectiveDate.ShouldBe(date);
		saved.CanApprove.ShouldBeFalse();
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Division_student_picker_pages_all_forty_records_and_searches_full_names()
	{
		var record = await CreateRecordAsync();
		var division = await CreateDivisionAsync(record.StandardId, 40);
		var actor = await CreateActorAsync(scopeRecord: record);
		var expected = await InTenantAsync(TenantId, async services =>
		{
			var students = Enumerable.Range(1, 40).Select(number => new Student(Guid.NewGuid(), TenantId,
				$"Picker{number:D2}", number == 25 ? "Middle" : null, "Student", record.YearId, Factory.SeededBoardId,
				Factory.SeededMediumId, Factory.SeededMediumStageId, record.StandardId, division,
				status: StudentLifeCycleStatusEnum.Enrolled)).ToArray();
			await services.GetRequiredService<IStudentRepository>().InsertManyAsync(students, true);
			return students.Select(student => student.Id).ToArray();
		});
		using var client = AsActor(actor, DirectoryView);
		client.DefaultRequestHeaders.Remove(TestAuthHandler.TestRolesHeader);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "RecordsStaff");
		var route = $"/api/students/records/list/{division}";
		var ids = new System.Collections.Generic.List<Guid>();
		for (var skip = 0; skip < 40; skip += 10)
		{
			var page = (await client.GetFromJsonAsync<PagedResultDto<StudentDto>>($"{route}?skipCount={skip}&maxResultCount=10", JsonOptions))!;
			page.TotalCount.ShouldBe(40);
			page.Items.Count.ShouldBe(10);
			ids.AddRange(page.Items.Select(student => student.StudentId));
		}
		ids.Distinct().Count().ShouldBe(40);
		ids.OrderBy(id => id).ShouldBe(expected.OrderBy(id => id));
		foreach (var search in new[] { "picker25", "picker25 middle student", "picker25 student" })
		{
			var result = (await client.GetFromJsonAsync<PagedResultDto<StudentDto>>(
				$"{route}?skipCount=0&maxResultCount=10&searchTerm={Uri.EscapeDataString(search)}", JsonOptions))!;
			result.TotalCount.ShouldBe(1, search);
			result.Items.Single().StudentId.ShouldBe(expected[24]);
		}
	}

	[Theory, TestTier(TestTraits.Tiers.Critical)]
	[InlineData("Identity", 1986)]
	[InlineData("Contact", 1988)]
	public async Task Division_student_list_obeys_published_masking_policy(string group, int startYear)
	{
		var restrictedActor = await CreateActorAsync(tenantWide: true);
		var authorizedActor = await CreateActorAsync(tenantWide: true);
		var fixture = await InTenantAsync(TenantId, async services =>
		{
			var users = services.GetRequiredService<IdentityUserManager>();
			(await users.AddToRoleAsync((await users.FindByIdAsync(authorizedActor.ToString()))!, "admin")).Succeeded.ShouldBeTrue();
			var year = await services.GetRequiredService<AcademicYearManager>().CreateAsync($"Privacy-{startYear}",
				new DateTime(startYear, 6, 1), new DateTime(startYear + 1, 5, 31));
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
			var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "English");
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);
			var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Primary");
			await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, true);
			var standard = await services.GetRequiredService<StandardManager>().CreateAsync(stage.Id, "Privacy class", 6, null);
			await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(standard, true);
			var division = await services.GetRequiredService<DivisionManager>().CreateAsync(standard.Id, "Privacy A", 30);
			await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, true);
			var student = Student.CreateDirectRegistration(Guid.NewGuid(), TenantId, "PrivateName", "Middle", "Student",
				year.Id, board.Id, medium.Id, stage.Id, standard.Id, division.Id,
				new DateTimeOffset(2015, 7, 1, 0, 0, 0, TimeSpan.Zero), GenderEnum.Female,
				"9000000001", "9000000002", "private@example.test", "Private address 1", "Private address 2", "Private address 3", "Surat",
				new ShikshaMitra.Common.State("Gujarat", "GJ"), new ShikshaMitra.Common.Country("India", "IN"), "395001");
			student.ChangeStatus(StudentLifeCycleStatusEnum.Enrolled);
			student.AssignGrNumber($"MASK-{startYear}", startYear);
			student.AssignRollNo(8);
			student.SetPhotoBlobName("synthetic-photo.jpg");
			await services.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
			var policy = StudentRecordsPolicy.Starter();
			policy.Access.Masks.Add(new() { FieldGroup = group, AllowedRoleNames = ["admin"] });
			var configuration = new StudentRecordsConfiguration(Guid.NewGuid(), TenantId, year.Id, policy.ToJson());
			var configurations = services.GetRequiredService<IRepository<StudentRecordsConfiguration, Guid>>();
			await configurations.InsertAsync(configuration, true);
			var version = new StudentRecordsPolicyVersion(Guid.NewGuid(), TenantId, configuration.Id, year.Id, 1, policy.ToJson());
			await services.GetRequiredService<IRepository<StudentRecordsPolicyVersion, Guid>>().InsertAsync(version, true);
			configuration.Publish(version.Id);
			await configurations.UpdateAsync(configuration, true);
			return (StudentId: student.Id, DivisionId: division.Id);
		});
		using var restricted = AsActor(restrictedActor, DirectoryView);
		using var authorized = AsActor(authorizedActor, DirectoryView);
		var route = $"/api/students/records/list/{fixture.DivisionId}";
		var page = (await restricted.GetFromJsonAsync<PagedResultDto<StudentDto>>(route, JsonOptions))!;
		page.TotalCount.ShouldBe(1);
		var masked = page.Items.ShouldHaveSingleItem();
		masked.StudentId.ShouldBe(fixture.StudentId);
		masked.RollNo.ShouldBe(8);
		masked.DateOfBirth.ShouldBeNull(); masked.Age.ShouldBeNull();
		masked.Address.ShouldBeNull(); masked.Address1.ShouldBeNull(); masked.Address2.ShouldBeNull(); masked.Address3.ShouldBeNull();
		masked.City.ShouldBeNull(); masked.Country.ShouldBeNull(); masked.State.ShouldBeNull(); masked.PinCode.ShouldBeNull();
		masked.PrimaryContactNo.ShouldBeNull(); masked.SecondaryContactNo.ShouldBeNull(); masked.Email.ShouldBeNull();
		if (group == "Identity")
		{
			masked.StudentName.ShouldBe("Restricted"); masked.FirstName.ShouldBeNull(); masked.MiddleName.ShouldBeNull(); masked.LastName.ShouldBeNull();
			masked.GrNo.ShouldBeNull(); masked.GrNumber.ShouldBeNull(); masked.Gender.ShouldBeNull(); masked.Category.ShouldBeNull();
			masked.HasPhoto.ShouldBeFalse(); masked.PhotoUrl.ShouldBeNull();
		}
		else
		{
			masked.FirstName.ShouldBe("PrivateName"); masked.GrNo.ShouldBe(startYear); masked.HasPhoto.ShouldBeTrue();
		}
		foreach (var search in new[] { "PrivateName", startYear.ToString(CultureInfo.InvariantCulture) })
		{
			var matches = (await restricted.GetFromJsonAsync<PagedResultDto<StudentDto>>($"{route}?searchTerm={search}", JsonOptions))!;
			matches.TotalCount.ShouldBe(group == "Identity" ? 0 : 1);
		}
		var visible = (await authorized.GetFromJsonAsync<PagedResultDto<StudentDto>>($"{route}?searchTerm=PrivateName", JsonOptions))!.Items.ShouldHaveSingleItem();
		visible.FirstName.ShouldBe("PrivateName"); visible.GrNo.ShouldBe(startYear);
		visible.DateOfBirth.ShouldNotBeNull(); visible.Age.ShouldNotBeNull(); visible.Category.ShouldNotBeNull();
		visible.Address!.ShouldContain("Private address 1"); visible.PrimaryContactNo.ShouldBe("9000000001");
		visible.SecondaryContactNo.ShouldBe("9000000002"); visible.Email.ShouldBe("private@example.test");
		visible.HasPhoto.ShouldBeTrue(); visible.PhotoUrl.ShouldNotBeNull();
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Records_HTTP_retired_promotion_cannot_persist_or_activate_an_out_of_scope_target_class()
	{
		var record = await CreateRecordAsync(); var actor = await CreateActorAsync(scopeRecord: record);
		var target = await InTenantAsync<TargetFixture>(TenantId, async services =>
		{
			var year = await CreateNextYearAsync(services, $"Http-{Guid.NewGuid():N}");
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
			var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "HTTP English");
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);
			var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "HTTP stage");
			await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, true);
			var allowed = await services.GetRequiredService<StandardManager>().CreateAsync(stage.Id, "HTTP allowed class", 6, null);
			var forbidden = await services.GetRequiredService<StandardManager>().CreateAsync(stage.Id, "HTTP forbidden class", 6, null);
			await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(allowed, true);
			await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(forbidden, true);
			var division = await services.GetRequiredService<DivisionManager>().CreateAsync(forbidden.Id, "HTTP target", 30);
			await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, true);
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new UserScopeAssignment(Guid.NewGuid(), TenantId, userId: actor,
				academicYearId: year.Id, educationBoardId: board.Id, educationMediumId: medium.Id, educationMediumStageId: stage.Id, standardId: allowed.Id), true);
			return new(year.Id, forbidden.Id, division.Id);
		});
		using var client = AsActor(actor, DirectoryView + ",Students.Records.Transitions.View,Students.Records.Transitions.Add");
		var input = new StudentRecordTransitionBatchInput
		{
			AcademicYearId = record.YearId, IdempotencyKey = Guid.NewGuid().ToString("N"),
			Items = [new() { StudentId = record.StudentId, Outcome = "Promote", TargetAcademicYearId = target.YearId, TargetStandardId = target.StandardId,
				TargetDivisionId = target.DivisionId, RollNumber = 12, EffectiveDate = AdmissionCycleWindowEvaluator.GetInstitutionDate(DateTime.UtcNow), Reason = "Target class must remain within staff scope" }]
		};
		using var previewResponse = await client.PostAsJsonAsync("/api/students/records/transitions/preview", input, JsonOptions);
		previewResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await previewResponse.Content.ReadAsStringAsync());
		using var rejected = await client.PostAsJsonAsync("/api/students/records/transitions/batches", input, JsonOptions);
		rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await rejected.Content.ReadAsStringAsync());
		(await rejected.Content.ReadAsStringAsync()).ShouldContain("Students:Records:InvalidTransition");
		await InTenantAsync(TenantId, async services =>
		{
			(await services.GetRequiredService<IRepository<StudentRecordTransitionBatch, Guid>>().CountAsync(b => b.IdempotencyKey == input.IdempotencyKey)).ShouldBe(0);
			(await services.GetRequiredService<IRepository<StudentRecordTransition, Guid>>().CountAsync(t => t.StudentId == record.StudentId)).ShouldBe(0);
			(await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().CountAsync(e => e.StudentId == record.StudentId && e.AcademicYearId == target.YearId)).ShouldBe(0);
			await AssertUnchangedClassAsync(services, record); return true;
		});
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task People_search_requires_a_directory_grant_and_student_scope()
	{
		const string staffView = ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View;
		var record = await CreateRecordAsync();
		var name = record.Name;
		var actor = await CreateActorAsync(scopeRecord: record);
		using var none = AsActor(actor, ShikshaMitraModulePermissions.Students);
		using var staffOnly = AsActor(actor, staffView);
		using var scoped = AsActor(actor, DirectoryView);
		using var unscoped = AsActor(await CreateActorAsync(), DirectoryView);
		var input = new { Query = name, Scope = "all", AcademicYearId = record.YearId };

		(await none.PostAsJsonAsync("/api/people-search", input, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await staffOnly.PostAsJsonAsync("/api/people-search", new { Query = name, Scope = "students" }, JsonOptions))
			.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

		using var allowedResult = await scoped.PostAsJsonAsync("/api/people-search", input, JsonOptions);
		allowedResult.StatusCode.ShouldBe(HttpStatusCode.OK, await allowedResult.Content.ReadAsStringAsync());
		allowedResult.Headers.CacheControl!.NoStore.ShouldBeTrue();
		var allowed = await allowedResult.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		var student = allowed.GetProperty("students").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == record.StudentId);
		student.GetProperty("boardName").GetString().ShouldBe(record.BoardName);
		student.GetProperty("hasPhoto").GetBoolean().ShouldBeFalse();
		await InTenantAsync(TenantId, async services =>
		{
			var repository = services.GetRequiredService<IStudentRepository>();
			var entity = await repository.GetInquiryForUpdateAsync(record.StudentId);
			entity.ShouldNotBeNull().SetPhotoBlobName($"test-photos/{record.StudentId}.jpg");
			await repository.UpdateAsync(entity, true);
			return true;
		});
		using var photoResult = await scoped.PostAsJsonAsync("/api/people-search", input, JsonOptions);
		photoResult.StatusCode.ShouldBe(HttpStatusCode.OK, await photoResult.Content.ReadAsStringAsync());
		var photoMatch = (await photoResult.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("students")
			.EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == record.StudentId);
		photoMatch.GetProperty("hasPhoto").GetBoolean().ShouldBeTrue();
		photoMatch.TryGetProperty("photoBlobName", out _).ShouldBeFalse();
		allowed.GetProperty("staff").GetArrayLength().ShouldBe(0);

		using var unscopedResult = await unscoped.PostAsJsonAsync("/api/people-search", input, JsonOptions);
		unscopedResult.StatusCode.ShouldBe(HttpStatusCode.OK, await unscopedResult.Content.ReadAsStringAsync());
		var denied = await unscopedResult.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		denied.GetProperty("students").GetArrayLength().ShouldBe(0);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task People_search_includes_verified_migration_but_requires_scope_and_excludes_pending_reviews()
	{
		var verified = await CreateRecordAsync(historicalStatus: StudentRecordLegacyOverride.MigrationVerifiedStatus);
		var pending = await CreateRecordAsync(historicalStatus: "Pending");
		using var scoped = AsActor(await CreateActorAsync(scopeRecord: verified), DirectoryView);
		using var unscoped = AsActor(await CreateActorAsync(), DirectoryView);
		var input = new { Query = verified.Name, Scope = "students", AcademicYearId = verified.YearId };
		using var allowed = await scoped.PostAsJsonAsync("/api/people-search", input, JsonOptions);
		allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());
		(await allowed.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("students").EnumerateArray()
			.ShouldContain(row => row.GetProperty("id").GetGuid() == verified.StudentId);
		using var denied = await unscoped.PostAsJsonAsync("/api/people-search", input, JsonOptions);
		denied.StatusCode.ShouldBe(HttpStatusCode.OK, await denied.Content.ReadAsStringAsync());
		(await denied.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("students").GetArrayLength().ShouldBe(0);
		using var pendingResult = await scoped.PostAsJsonAsync("/api/people-search",
			new { Query = pending.Name, Scope = "students", AcademicYearId = pending.YearId }, JsonOptions);
		pendingResult.StatusCode.ShouldBe(HttpStatusCode.OK, await pendingResult.Content.ReadAsStringAsync());
		(await pendingResult.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("students").GetArrayLength().ShouldBe(0);
	}

	[Fact, TestTier(TestTraits.Tiers.Important)]
	public async Task People_search_matches_staff_ID_and_rejects_an_oversized_query()
	{
		var employee = await ShikshaMitra.HR.Employees.EmployeeTestHelper.CreateEmployeeAsync(Client, "PeopleSearch");
		var code = employee.EmployeeCode;
		using var staff = AsActor(await CreateActorAsync(tenantWide: true), ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View);
		using var match = await staff.PostAsJsonAsync("/api/people-search", new { Query = code, Scope = "staff" }, JsonOptions);
		match.StatusCode.ShouldBe(HttpStatusCode.OK, await match.Content.ReadAsStringAsync());
		var results = await match.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		results.GetProperty("staff")[0].GetProperty("id").GetGuid().ShouldBe(employee.Id);
		results.GetProperty("staff")[0].TryGetProperty("email", out _).ShouldBeFalse();
		results.GetProperty("staff")[0].GetProperty("hasPhoto").GetBoolean().ShouldBeFalse();
		results.GetProperty("staff")[0].TryGetProperty("profilePictureBlobName", out _).ShouldBeFalse();
		var photographedEmployee = await ShikshaMitra.HR.Employees.EmployeeTestHelper.CreateEmployeeWithPictureAsync(Client, "PeopleSearchPhoto");
		using var photographedMatch = await staff.PostAsJsonAsync("/api/people-search",
			new { Query = photographedEmployee.EmployeeCode, Scope = "staff" }, JsonOptions);
		photographedMatch.StatusCode.ShouldBe(HttpStatusCode.OK, await photographedMatch.Content.ReadAsStringAsync());
		var photoMatch = (await photographedMatch.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("staff")
			.EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == photographedEmployee.Id);
		photoMatch.GetProperty("hasPhoto").GetBoolean().ShouldBeTrue();
		photoMatch.TryGetProperty("profilePictureBlobName", out _).ShouldBeFalse();
		results.GetProperty("students").GetArrayLength().ShouldBe(0);

		const string staffView = ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View;
		using var unscoped = AsActor(await CreateActorAsync(), staffView);
		using var restricted = await unscoped.PostAsJsonAsync("/api/people-search", new { Query = code, Scope = "staff" }, JsonOptions);
		restricted.StatusCode.ShouldBe(HttpStatusCode.OK, await restricted.Content.ReadAsStringAsync());
		(await restricted.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("staff").GetArrayLength().ShouldBe(0);

		using var inactive = AsActor(await CreateActorAsync(tenantWide: true, active: false), staffView);
		using var inactiveResponse = await inactive.PostAsJsonAsync("/api/people-search", new { Query = code, Scope = "staff" }, JsonOptions);
		inactiveResponse.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

		using var invalid = await staff.PostAsJsonAsync("/api/people-search", new { Query = new string('a', 81), Scope = "staff" }, JsonOptions);
		invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}


	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task People_search_excludes_students_with_a_published_identity_mask()
	{
		var name = $"MaskedSearch-{Guid.NewGuid():N}";
		var yearId = await InTenantAsync(TenantId, async services =>
		{
			var year = await services.GetRequiredService<AcademicYearManager>()
				.CreateAsync(name, new DateTime(1999, 6, 1), new DateTime(2000, 5, 31));
			await services.GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, true);
			var board = await services.GetRequiredService<EducationBoardManager>().CreateAsync(year.Id, EducationBoardType.CBSE);
			await services.GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, true);
			var medium = await services.GetRequiredService<EducationMediumManager>().CreateAsync(board.Id, "Masked English");
			await services.GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, true);
			var stage = await services.GetRequiredService<EducationMediumStageManager>().CreateAsync(medium.Id, "Masked stage");
			await services.GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, true);
			var student = new Student(Guid.NewGuid(), TenantId, name, null, "Student", year.Id, board.Id,
				medium.Id, stage.Id, status: StudentLifeCycleStatusEnum.Enrolled);
			await services.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
			var approved = new StudentRecordLegacyOverride(Guid.NewGuid(), TenantId, student.Id,
				Guid.Parse(TestAuthHandler.TestUserId), "Verified masked search fixture", null);
			approved.Decide(Guid.NewGuid(), true, "Verified by a different reviewer", DateTime.UtcNow);
			await services.GetRequiredService<IRepository<StudentRecordLegacyOverride, Guid>>().InsertAsync(approved, true);

			var policy = StudentRecordsPolicy.Starter();
			policy.Access.Masks.Add(new() { FieldGroup = "Identity", AllowedRoleNames = ["UnassignedSearchRole"] });
			var config = new StudentRecordsConfiguration(Guid.NewGuid(), TenantId, year.Id, policy.ToJson());
			var version = new StudentRecordsPolicyVersion(Guid.NewGuid(), TenantId, config.Id, year.Id, 1, policy.ToJson());
			await services.GetRequiredService<IRepository<StudentRecordsConfiguration, Guid>>().InsertAsync(config, true);
			await services.GetRequiredService<IRepository<StudentRecordsPolicyVersion, Guid>>().InsertAsync(version, true);
			config.Publish(version.Id);
			await services.GetRequiredService<IRepository<StudentRecordsConfiguration, Guid>>().UpdateAsync(config, true);
			return year.Id;
		});
		using var actor = AsActor(await CreateActorAsync(tenantWide: true), DirectoryView);
		using var response = await actor.PostAsJsonAsync("/api/people-search",
			new { Query = name, Scope = "students", AcademicYearId = yearId }, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var result = await response.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		result.GetProperty("students").GetArrayLength().ShouldBe(0);
	}

	private static async Task AssertUnchangedClassAsync(IServiceProvider services, RecordFixture record)
	{
		var query = await services.GetRequiredService<IStudentRepository>().GetQueryableAsync();
		(await services.GetRequiredService<IAsyncQueryableExecuter>().SingleAsync(query.Where(s => s.Id == record.StudentId).Select(s => s.StandardId))).ShouldBe(record.StandardId);
	}
	private HttpClient AsActor(Guid actorId, string permissions, Guid? tenantId = null)
	{
		var client = Factory.CreateClient(); var tenant = (tenantId ?? TenantId).ToString();
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, actorId.ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "admin");
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, tenant);
		client.DefaultRequestHeaders.Add("__tenant", tenant);
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, permissions); return client;
	}
	private static async Task<PagedResultDto<StudentDirectoryItemDto>> DirectoryAsync(HttpClient client, Guid studentId)
	{
		using var response = await client.GetAsync($"/api/students/records/directory?studentId={studentId}");
		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		var result = await response.Content.ReadFromJsonAsync<Result<PagedResultDto<StudentDirectoryItemDto>>>(JsonOptions);
		result.ShouldNotBeNull(); result.Data.ShouldNotBeNull(); return result.Data;
	}
	private Task<Guid> CreateActorAsync(Guid? tenantId = null, bool tenantWide = false, bool active = true, RecordFixture? scopeRecord = null) => InTenantAsync(tenantId ?? TenantId, async services =>
	{
		var id = Guid.NewGuid(); var user = new IdentityUser(id, $"records-http-{id:N}", $"{id:N}@example.test", tenantId ?? TenantId); user.SetIsActive(active);
		await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(user, true);
		if (tenantWide || scopeRecord != null)
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenantId ?? TenantId, userId: id,
				academicYearId: scopeRecord?.YearId, educationBoardId: scopeRecord == null ? null : Factory.SeededBoardId,
				educationMediumId: scopeRecord == null ? null : Factory.SeededMediumId, educationMediumStageId: scopeRecord == null ? null : Factory.SeededMediumStageId,
				standardId: scopeRecord?.StandardId, description: "Isolated Records HTTP regression actor"), true);
		return id;
	});

	// The database is shared. A year that overlaps a seeded one makes other tests' lookups by date ambiguous.
	private static async Task<AcademicYear> CreateNextYearAsync(IServiceProvider services, string name)
	{
		var years = await services.GetRequiredService<IRepository<AcademicYear, Guid>>().GetListAsync();
		var latest = years.MaxBy(x => x.EndDate)!;
		return await services.GetRequiredService<AcademicYearManager>()
			.CreateAsync(name, latest.StartDate.AddYears(1), latest.EndDate.AddYears(1));
	}

	private Task<RecordFixture> CreateRecordAsync(ParentGuardianDetails? father = null, string historicalStatus = "Approved") => InTenantAsync<RecordFixture>(TenantId, async services =>
	{
		var board = await services.GetRequiredService<IRepository<EducationBoard, Guid>>().GetAsync(Factory.SeededBoardId);
		var division = await services.GetRequiredService<DivisionManager>().CreateAsync(Factory.SeededStandardId, $"Http-{Guid.NewGuid():N}", 30);
		await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, true);
		var target = await services.GetRequiredService<StandardManager>().CreateAsync(Factory.SeededMediumStageId, $"Http-{Guid.NewGuid():N}", 6, null);
		await services.GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(target, true);
		var targetDivision = await services.GetRequiredService<DivisionManager>().CreateAsync(target.Id, "HTTP target", 30);
		await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(targetDivision, true);
		var id = Guid.NewGuid(); var name = $"RecordHttp-{id:N}";
		var student = new Student(id, TenantId, name, null, "Student", board.AcademicYearId, board.Id, Factory.SeededMediumId, Factory.SeededMediumStageId,
			Factory.SeededStandardId, division.Id, status: StudentLifeCycleStatusEnum.Enrolled);
		if (father != null) student.UpdateFamilyInfo(father, null, null, null);
		await services.GetRequiredService<IStudentRepository>().InsertAsync(student, true);
		await services.GetRequiredService<IRepository<StudentEnrollment, Guid>>().InsertAsync(StudentEnrollment.Create(Guid.NewGuid(), TenantId, id, board.AcademicYearId, student.StandardId, division.Id, 12), true);
		var reviewerId = Guid.NewGuid();
		await services.GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(new IdentityUser(reviewerId, $"records-review-{reviewerId:N}", $"{reviewerId:N}@example.test", TenantId), true);
		var historical = historicalStatus == StudentRecordLegacyOverride.MigrationVerifiedStatus
			? StudentRecordLegacyOverride.CreateVerifiedMigration(Guid.NewGuid(), TenantId, id, Guid.Parse(TestAuthHandler.TestUserId), new string('a', 64), 2, DateTime.UtcNow)
			: new StudentRecordLegacyOverride(Guid.NewGuid(), TenantId, id, Guid.Parse(TestAuthHandler.TestUserId), "Verified isolated historical school register", null);
		if (historicalStatus == "Approved") historical.Decide(reviewerId, true, "Historical evidence verified", DateTime.UtcNow);
		await services.GetRequiredService<IRepository<StudentRecordLegacyOverride, Guid>>().InsertAsync(historical, true);
		return new(id, name, board.AcademicYearId, Factory.SeededStandardId, division.Id, target.Id, targetDivision.Id, board.Name);
	});
	private Task<Guid> CreateDivisionAsync(Guid standardId, int strength = 30) => InTenantAsync(TenantId, async services =>
	{
		var division = await services.GetRequiredService<DivisionManager>().CreateAsync(standardId, $"Http-{Guid.NewGuid():N}", strength);
		await services.GetRequiredService<IRepository<Division, Guid>>().InsertAsync(division, true);
		return division.Id;
	});
	private async Task<T> InTenantAsync<T>(Guid tenantId, Func<IServiceProvider, Task<T>> action)
	{
		using var services = Factory.Services.CreateScope();
		using var tenant = services.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var work = services.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
		var result = await action(services.ServiceProvider); await work.CompleteAsync(); return result;
	}
	private sealed record RecordFixture(Guid StudentId, string Name, Guid YearId, Guid StandardId, Guid DivisionId, Guid TargetStandardId, Guid TargetDivisionId, string BoardName);
	private sealed record TargetFixture(Guid YearId, Guid StandardId, Guid DivisionId);
}
