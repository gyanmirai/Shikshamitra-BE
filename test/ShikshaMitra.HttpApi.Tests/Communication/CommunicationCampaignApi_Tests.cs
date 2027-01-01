using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Common;
using ShikshaMitra.Application.Contracts.Communication.Settings;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Communication;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Records.Settings;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.Communication)]
public class CommunicationCampaignApi_Tests : ShikshaMitraApiTestBase
{
	private const string CampaignsUrl = "/api/communication/campaigns";
	private const string ProviderSettingsUrl = "/api/communication/provider-settings";
	private const string ApprovalRulesUrl = "/api/communication/approval-rules";
	private const string RepliesUrl = "/api/communication/replies";

	public CommunicationCampaignApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Campaign_Publish_Should_Require_Approval_Then_Create_Delivery_And_Usage_Ledgers()
	{
		await CreateProviderAsync(CommunicationChannelType.WhatsApp);
		await CreateProviderAsync(CommunicationChannelType.Email);

		var recipientId = Guid.NewGuid();
		var audience = new CommunicationAudienceDefinitionDto
		{
			ParentsFirst = true,
			ExplicitRecipients =
			{
				new CommunicationExplicitRecipientDto
				{
					RecipientType = "ParentGuardian",
					RecipientId = recipientId,
					DisplayName = "Aarav Parent",
					Email = "parent@example.test",
					MobileNumber = "+919999999999",
					PreferredLanguageCode = "en",
					IsParentDefault = true
				}
			}
		};

		var preview = await PostAndReadAsync<CommunicationAudiencePreviewDto>(
			$"{CampaignsUrl}/audience/preview",
			audience);
		preview.TotalRecipientCount.ShouldBe(1);
		preview.EligibleRecipientCount.ShouldBe(1);
		preview.ParentsFirst.ShouldBeTrue();

		var campaign = await PostAndReadAsync<CommunicationCampaignDto>(
			CampaignsUrl,
			new CreateUpdateCommunicationCampaignDto
			{
				AcademicMediumId = Factory.SeededMediumId,
				CampaignType = "Notification",
				SourceModule = CommunicationSourceModule.Student,
				Title = $"Fee reminder {Guid.NewGuid():N}",
				Subject = "Fee reminder",
				Body = "Please review the fee reminder link.",
				ImportanceLevel = CommunicationImportanceLevel.Urgent,
				ApprovalRequired = true,
				AudienceDefinition = audience,
				Channels = { CommunicationChannelType.WhatsApp, CommunicationChannelType.Email },
				FallbackOrder = { CommunicationChannelType.WhatsApp, CommunicationChannelType.Email },
				LinkUrl = "https://school.example.test/fees/reminder"
			});
		campaign.Status.ShouldBe(CommunicationCampaignStatus.PendingApproval);
		campaign.RecipientCount.ShouldBe(1);

		var blockedPublish = await Client.PutAsync($"{CampaignsUrl}/{campaign.Id}/publish", content: null);
		blockedPublish.StatusCode.ShouldNotBe(HttpStatusCode.OK);

		var approvedResponse = await Client.PutAsJsonAsync(
			$"{CampaignsUrl}/{campaign.Id}/approve",
			new CommunicationApprovalDto { Reason = "Checked by communication approver" },
			JsonOptions);
		approvedResponse.EnsureSuccessStatusCode();

		var publishResponse = await Client.PutAsync($"{CampaignsUrl}/{campaign.Id}/publish", content: null);
		publishResponse.EnsureSuccessStatusCode();
		var published = await publishResponse.Content.ReadFromJsonAsync<CommunicationCampaignDto>(JsonOptions)
			?? throw new InvalidOperationException("Published campaign response was empty.");

		published.Status.ShouldBe(CommunicationCampaignStatus.Queued);
		published.RecipientCount.ShouldBe(1);
		published.QueuedCount.ShouldBe(2);
		published.FailedCount.ShouldBe(0);

		var attempts = await GetAndReadAsync<PagedResultDto<DeliveryAttemptDto>>(
			$"/api/communication/delivery-attempts?campaignId={campaign.Id}&maxResultCount=20");
		attempts.TotalCount.ShouldBe(2);
		attempts.Items.Select(x => x.Channel).ShouldContain(CommunicationChannelType.WhatsApp);
		attempts.Items.Select(x => x.Channel).ShouldContain(CommunicationChannelType.Email);
		attempts.Items.All(x => x.Status == CommunicationDeliveryStatus.Queued).ShouldBeTrue();

		var usage = await GetAndReadAsync<PagedResultDto<UsageLedgerEntryDto>>(
			$"/api/communication/usage-ledger?campaignId={campaign.Id}&maxResultCount=20");
		usage.TotalCount.ShouldBe(2);
		usage.Items.Sum(x => x.AttemptCount).ShouldBe(2);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Publish_Should_Block_When_Channel_Provider_Is_Missing()
	{
		await DisableProvidersAsync(CommunicationChannelType.Sms);

		var campaign = await CreateCampaignAsync(
			"Notification",
			CommunicationSourceModule.Manual,
			new CommunicationAudienceDefinitionDto
			{
				ExplicitRecipients =
				{
					new CommunicationExplicitRecipientDto
					{
						DisplayName = "Missing Provider Parent",
						MobileNumber = "+919888888888"
					}
				}
			},
			CommunicationChannelType.Sms);

		var publishResponse = await Client.PutAsync($"{CampaignsUrl}/{campaign.Id}/publish", content: null);
		publishResponse.StatusCode.ShouldNotBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Consent_Required_Provider_Should_Skip_Unconsented_Recipients_And_Record_Ledgers()
	{
		await CreateProviderAsync(CommunicationChannelType.Sms, consentRequired: true);
		var destination = $"+91{RandomNumberGenerator.GetInt32(700000000, 999999999)}";

		var campaign = await CreateCampaignAsync(
			"Notification",
			CommunicationSourceModule.Student,
			new CommunicationAudienceDefinitionDto
			{
				ExplicitRecipients =
				{
					new CommunicationExplicitRecipientDto
					{
						DisplayName = "Consent Pending Parent",
						MobileNumber = destination
					}
				}
			},
			CommunicationChannelType.Sms);

		var published = await PublishAsync(campaign.Id);
		published.Status.ShouldBe(CommunicationCampaignStatus.Failed);
		published.FailedCount.ShouldBe(1);

		var attempts = await GetAttemptsAsync(campaign.Id);
		attempts.TotalCount.ShouldBe(1);
		attempts.Items[0].Status.ShouldBe(CommunicationDeliveryStatus.Skipped);
		attempts.Items[0].ErrorCode.ShouldBe("CONSENT_REQUIRED");

		var usage = await GetUsageAsync(campaign.Id);
		usage.TotalCount.ShouldBe(1);
		usage.Items[0].AttemptCount.ShouldBe(1);
		usage.Items[0].FailedCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Approval_Rule_Should_Block_Publish_Until_Authorized_Approval()
	{
		await CreateProviderAsync(CommunicationChannelType.InApp);

		var ruleResponse = await Client.PostAsJsonAsync(
			ApprovalRulesUrl,
			new CreateUpdateCommunicationApprovalRuleDto
			{
				RuleName = $"Urgent audience approval {Guid.NewGuid():N}",
				IsEnabled = true,
				CampaignType = "Notification",
				SourceModule = CommunicationSourceModule.Student,
				Channel = CommunicationChannelType.InApp,
				MinimumAudienceSize = 1,
				ImportanceLevel = CommunicationImportanceLevel.Urgent,
				RequiresApproval = true
			},
			JsonOptions);
		ruleResponse.EnsureSuccessStatusCode();

		var campaign = await CreateCampaignAsync(
			"Notification",
			CommunicationSourceModule.Student,
			new CommunicationAudienceDefinitionDto
			{
				ExplicitRecipients =
				{
					new CommunicationExplicitRecipientDto
					{
						DisplayName = "Rule Recipient",
						UserId = Guid.NewGuid()
					}
				}
			},
			CommunicationChannelType.InApp,
			CommunicationImportanceLevel.Urgent);

		campaign.ApprovalRequired.ShouldBeTrue();
		campaign.Status.ShouldBe(CommunicationCampaignStatus.PendingApproval);

		var blockedPublish = await Client.PutAsync($"{CampaignsUrl}/{campaign.Id}/publish", content: null);
		blockedPublish.StatusCode.ShouldNotBe(HttpStatusCode.OK);

		await ApproveAsync(campaign.Id);
		var published = await PublishAsync(campaign.Id);
		published.Status.ShouldBe(CommunicationCampaignStatus.Queued);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Published_Campaign_Delete_Should_Be_Blocked_And_Cancel_Should_Retain_Ledgers()
	{
		await CreateProviderAsync(CommunicationChannelType.InApp);
		var campaign = await CreateCampaignAsync(
			"Notification",
			CommunicationSourceModule.Manual,
			new CommunicationAudienceDefinitionDto
			{
				ExplicitRecipients =
				{
					new CommunicationExplicitRecipientDto
					{
						DisplayName = "Retained Ledger Recipient",
						UserId = Guid.NewGuid()
					}
				}
			},
			CommunicationChannelType.InApp);

		await PublishAsync(campaign.Id);

		var deleteResponse = await Client.DeleteAsync($"{CampaignsUrl}/{campaign.Id}");
		deleteResponse.StatusCode.ShouldNotBe(HttpStatusCode.OK);

		var cancelResponse = await Client.PutAsync($"{CampaignsUrl}/{campaign.Id}/cancel", content: null);
		cancelResponse.EnsureSuccessStatusCode();
		var cancelled = await cancelResponse.Content.ReadFromJsonAsync<CommunicationCampaignDto>(JsonOptions)
			?? throw new InvalidOperationException("Cancel response was empty.");
		cancelled.Status.ShouldBe(CommunicationCampaignStatus.Cancelled);

		var attempts = await GetAttemptsAsync(campaign.Id);
		attempts.TotalCount.ShouldBe(1);

		var usage = await GetUsageAsync(campaign.Id);
		usage.TotalCount.ShouldBe(1);
		usage.Items[0].AttemptCount.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Reply_Capture_And_Assignment_Should_Update_Inbox_Status()
	{
		await CreateProviderAsync(CommunicationChannelType.InApp);
		var campaign = await CreateCampaignAsync(
			"Notification",
			CommunicationSourceModule.Manual,
			new CommunicationAudienceDefinitionDto
			{
				ExplicitRecipients =
				{
					new CommunicationExplicitRecipientDto
					{
						DisplayName = "Reply Recipient",
						UserId = Guid.NewGuid()
					}
				}
			},
			CommunicationChannelType.InApp);
		await PublishAsync(campaign.Id);
		var attempt = (await GetAttemptsAsync(campaign.Id)).Items.Single();

		var reply = await PostAndReadAsync<CommunicationReplyDto>(
			RepliesUrl,
			new CaptureCommunicationReplyDto
			{
				CampaignId = campaign.Id,
				DeliveryAttemptId = attempt.Id,
				RecipientSnapshotId = attempt.RecipientSnapshotId,
				Channel = CommunicationChannelType.InApp,
				FromAddress = attempt.Destination,
				Body = "Please call me back."
			});

		reply.Status.ShouldBe(CommunicationReplyStatus.Open);

		var assignResponse = await Client.PutAsJsonAsync(
			$"{RepliesUrl}/{reply.Id}/assign",
			new AssignCommunicationReplyDto
			{
				AssignedDepartment = "Admin Office",
				Status = CommunicationReplyStatus.Assigned,
				InternalNotes = "Follow up today"
			},
			JsonOptions);
		assignResponse.EnsureSuccessStatusCode();
		var assigned = await assignResponse.Content.ReadFromJsonAsync<CommunicationReplyDto>(JsonOptions)
			?? throw new InvalidOperationException("Assign response was empty.");
		assigned.Status.ShouldBe(CommunicationReplyStatus.Assigned);
		assigned.AssignedDepartment.ShouldBe("Admin Office");
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Unsupported_Source_Filters_Should_Appear_In_Preview_And_Block_Publish()
	{
		await CreateProviderAsync(CommunicationChannelType.InApp);
		var audience = new CommunicationAudienceDefinitionDto
		{
			ExplicitRecipients =
			{
				new CommunicationExplicitRecipientDto
				{
					DisplayName = "Fee Filter Recipient",
					UserId = Guid.NewGuid()
				}
			},
			Filters =
			{
				new CommunicationAudienceFilterDto
				{
					Field = "finance.feeStatus",
					Operator = "Equals",
					Value = "Overdue"
				}
			}
		};

		var preview = await PostAndReadAsync<CommunicationAudiencePreviewDto>(
			$"{CampaignsUrl}/audience/preview",
			audience);
		preview.CanPublish.ShouldBeFalse();
		preview.BlockingIssues.Count.ShouldBeGreaterThan(0);

		var campaign = await CreateCampaignAsync(
			"Notification",
			CommunicationSourceModule.Finance,
			audience,
			CommunicationChannelType.InApp);

		var publishResponse = await Client.PutAsync($"{CampaignsUrl}/{campaign.Id}/publish", content: null);
		publishResponse.StatusCode.ShouldNotBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Student_Audience_Should_Resolve_Parent_First_Recipient()
	{
		var (studentId, _) = await CreateStudentWithParentContactAsync();

		var preview = await PostAndReadAsync<CommunicationAudiencePreviewDto>(
			$"{CampaignsUrl}/audience/preview",
			new CommunicationAudienceDefinitionDto
			{
				StudentIds = { studentId },
				ParentsFirst = true
			});

		preview.TotalRecipientCount.ShouldBe(1);
		preview.SampleRecipients[0].RecipientType.ShouldBe("ParentGuardian");
		preview.SampleRecipients[0].IsParentDefault.ShouldBeTrue();
		preview.SampleRecipients[0].MobileNumber.ShouldNotBeNullOrWhiteSpace();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Announcement_Personalization_Uses_The_Resolved_Students_Placement()
	{
		var (studentId, yearId) = await CreateStudentWithParentContactAsync("Personalization", DateTime.Today);
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var serviceScope = Factory.Services.CreateScope();
		var services = serviceScope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = services.GetRequiredService<ShikshaMitraDbContext>();
		var student = await db.Set<Student>().IgnoreAutoIncludes().SingleAsync(row => row.Id == studentId);
		var grNumber = $"GR-{Guid.NewGuid():N}"[..15];
		student.AssignGrNumber(grNumber);
		var house = new HouseSettings(Guid.NewGuid(), "Personalization house", "#00AA00", student.AcademicMediumId) { TenantId = tenantId };
		var enrollment = StudentEnrollment.Create(Guid.NewGuid(), tenantId, studentId, yearId, student.StandardId, student.DivisionId, rollNumber: 23);
		enrollment.AssignHouse(house.Id);
		db.Add(house);
		db.Add(enrollment);
		await db.SaveChangesAsync();
		var className = await db.Set<Standard>().Where(row => row.Id == student.StandardId).Select(row => row.Name).SingleAsync();
		var divisionName = await db.Set<Division>().Where(row => row.Id == student.DivisionId).Select(row => row.Name).SingleAsync();
		var resolver = services.GetRequiredService<ICommunicationAudienceResolver>();
		var result = await resolver.ResolveAsync(Guid.NewGuid(), new CommunicationAudienceDefinitionDto
		{
			StudentIds = [studentId], ParentsFirst = true,
			ExplicitRecipients = [new() { RecipientId = studentId, RecipientType = "ParentGuardian", DisplayName = "Unverified contact", Email = "external@example.test" }]
		}, yearId, new UserScopeContext { IsAdmin = true, TenantId = tenantId }, includeAnnouncementFields: true);
		var resolved = result.Recipients.Single(row => row.DisplayName != "Unverified contact");
		var fields = result.AnnouncementFields[resolved.Id];
		fields["student_id"].ShouldBe(studentId.ToString("D"));
		fields["student_name"].ShouldBe("Personalization Parent");
		fields["student_class"].ShouldBe(className);
		fields["student_division"].ShouldBe(divisionName);
		fields["student_roll_number"].ShouldBe("23");
		fields["student_gr_number"].ShouldBe(grNumber);
		fields["student_house"].ShouldBe(house.Name);
		result.AnnouncementFields.ShouldNotContainKey(result.Recipients.Single(row => row.DisplayName == "Unverified contact").Id);
		await unit.CompleteAsync();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Group_Audience_Should_Resolve_User_Destinations()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "CommGroup", factory: Factory);
		employee.UserId.ShouldNotBeNull();
		await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
		var group = await CreateEmployeeGroupAsync(employee.Id);

		var preview = await PostAndReadAsync<CommunicationAudiencePreviewDto>(
			$"{CampaignsUrl}/audience/preview",
			new CommunicationAudienceDefinitionDto
			{
				GroupIds = { group.Id }
			});

		preview.GroupRecipientCount.ShouldBe(1);
		preview.TotalRecipientCount.ShouldBe(1);
		preview.SampleRecipients[0].UserId.ShouldBe(employee.UserId);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Student_Group_Should_Resolve_Parent_Recipients_From_Current_Matches()
	{
		var marker = $"CommParent{Guid.NewGuid():N}"[..20];
		var input = new CreateUpdateGroupDto
		{
			Name = marker,
			RuleBased = new RuleBasedSelectionDto
			{
				StudentFilters = [new() { Field = StudentRuleField.Name, Operator = RuleOperator.Equals, Value = marker }]
			}
		};
		using var response = await Client.PostAsJsonAsync($"/api/groups?academicYearId={Factory.SeededAcademicYearId}", input, JsonOptions);
		response.EnsureSuccessStatusCode();
		var group = await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions);
		group.ShouldNotBeNull();
		group.StudentCount.ShouldBe(0);

		await CreateStudentWithParentContactAsync(marker);
		var preview = await PostAndReadAsync<CommunicationAudiencePreviewDto>(
			$"{CampaignsUrl}/audience/preview", new CommunicationAudienceDefinitionDto
			{
				GroupIds = { group.Id },
				ParentsFirst = true
			});

		preview.GroupRecipientCount.ShouldBe(1);
		preview.SampleRecipients.Single().RecipientType.ShouldBe("ParentGuardian");
	}

	private async Task<ChannelProviderSettingDto> CreateProviderAsync(
		CommunicationChannelType channel,
		bool consentRequired = false,
		bool templateApprovalRequired = false)
	{
		var response = await Client.PostAsJsonAsync(
			ProviderSettingsUrl,
			new CreateUpdateChannelProviderSettingDto
			{
				Channel = channel,
				ProviderName = $"Test {channel} {Guid.NewGuid():N}",
				IsEnabled = true,
				IsDefault = true,
				ConsentRequired = consentRequired,
				TemplateApprovalRequired = templateApprovalRequired,
				Status = CommunicationProviderStatus.Enabled
			},
			JsonOptions);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<ChannelProviderSettingDto>(JsonOptions)
			?? throw new InvalidOperationException("Provider setting response was empty.");
	}

	private async Task DisableProvidersAsync(CommunicationChannelType channel)
	{
		var providers = await GetAndReadAsync<PagedResultDto<ChannelProviderSettingDto>>(
			$"{ProviderSettingsUrl}?channel={(int)channel}&maxResultCount=1000");

		foreach (var provider in providers.Items)
		{
			var response = await Client.PutAsJsonAsync(
				$"{ProviderSettingsUrl}/{provider.Id}",
				new CreateUpdateChannelProviderSettingDto
				{
					Channel = provider.Channel,
					ProviderName = provider.ProviderName,
					SenderId = provider.SenderId,
					IsEnabled = false,
					IsDefault = false,
					ConfigurationJson = provider.ConfigurationJson,
					SecretReference = provider.SecretReference,
					FallbackOrder = provider.FallbackOrder,
					DailyQuota = provider.DailyQuota,
					MonthlyQuota = provider.MonthlyQuota,
					ConsentRequired = provider.ConsentRequired,
					TemplateApprovalRequired = provider.TemplateApprovalRequired,
					Status = CommunicationProviderStatus.Disabled
				},
				JsonOptions);
			response.EnsureSuccessStatusCode();
		}
	}

	private async Task<CommunicationCampaignDto> CreateCampaignAsync(
		string campaignType,
		CommunicationSourceModule sourceModule,
		CommunicationAudienceDefinitionDto audience,
		CommunicationChannelType channel,
		CommunicationImportanceLevel importanceLevel = CommunicationImportanceLevel.Normal)
	{
		return await PostAndReadAsync<CommunicationCampaignDto>(
			CampaignsUrl,
			new CreateUpdateCommunicationCampaignDto
			{
				AcademicMediumId = Factory.SeededMediumId,
				CampaignType = campaignType,
				SourceModule = sourceModule,
				Title = $"Communication test {Guid.NewGuid():N}",
				Subject = "Communication test",
				Body = "Operational communication regression message.",
				ImportanceLevel = importanceLevel,
				AudienceDefinition = audience,
				Channels = { channel },
				FallbackOrder = { channel }
			});
	}

	private async Task<CommunicationCampaignDto> PublishAsync(Guid campaignId)
	{
		var response = await Client.PutAsync($"{CampaignsUrl}/{campaignId}/publish", content: null);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<CommunicationCampaignDto>(JsonOptions)
			?? throw new InvalidOperationException("Publish response was empty.");
	}

	private async Task ApproveAsync(Guid campaignId)
	{
		var response = await Client.PutAsJsonAsync(
			$"{CampaignsUrl}/{campaignId}/approve",
			new CommunicationApprovalDto { Reason = "Approved by regression test" },
			JsonOptions);
		response.EnsureSuccessStatusCode();
	}

	private async Task<PagedResultDto<DeliveryAttemptDto>> GetAttemptsAsync(Guid campaignId)
	{
		return await GetAndReadAsync<PagedResultDto<DeliveryAttemptDto>>(
			$"/api/communication/delivery-attempts?campaignId={campaignId}&maxResultCount=20");
	}

	private async Task<PagedResultDto<UsageLedgerEntryDto>> GetUsageAsync(Guid campaignId)
	{
		return await GetAndReadAsync<PagedResultDto<UsageLedgerEntryDto>>(
			$"/api/communication/usage-ledger?campaignId={campaignId}&maxResultCount=20");
	}

	private async Task<GroupDto> CreateEmployeeGroupAsync(Guid employeeId)
	{
		var input = new CreateUpdateGroupDto
		{
			Name = $"CommGroup{Guid.NewGuid():N}"[..20],
			NameBased = new NameBasedSelectionDto
			{
				SelectedMembers =
				{
					new CreateGroupMemberDto
					{
						MemberType = GroupMemberType.Employee,
						MemberId = employeeId
					}
				}
			}
		};

		var response = await Client.PostAsJsonAsync(
			$"/api/groups?academicYearId={Factory.SeededAcademicYearId}",
			input,
			JsonOptions);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions)
			?? throw new InvalidOperationException("Group response was empty.");
	}

	[Fact]
	public async Task Configured_meeting_type_is_used_for_scheduling_and_can_be_archived_after_use()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		const string meetingTypes = "/api/communication/settings/meeting-types";
		const string eventTypes = "/api/communication/settings/event-types";
		const string schedules = "/api/communication/schedules";
		var start = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(7).AddHours(10), DateTimeKind.Unspecified);
		var (studentId, yearId) = await CreateStudentWithParentContactAsync("Planning", start);
		var suffix = Guid.NewGuid().ToString("N")[..8];
		var type = await PostAndReadAsync<CommunicationSettingDto>(meetingTypes,
			new CommunicationSettingInput { Name = $"Staff meeting {suffix}" });
		var eventType = await PostAndReadAsync<CommunicationSettingDto>(eventTypes,
			new CommunicationSettingInput { Name = $"School event {suffix}" });

		using var scheduler = Factory.CreateClient();
		scheduler.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, "Communication.Announcements.Add");
		async Task<List<CommunicationGroupAudienceDto>> ReadCategoriesAsync(string kind) =>
			(await scheduler.GetFromJsonAsync<List<CommunicationGroupAudienceDto>>(
				$"{schedules}/categories?academicYearId={yearId}&kind={kind}", JsonOptions))!;
		using var settingsWithoutGrant = await scheduler.GetAsync(meetingTypes);
		Assert.Equal(HttpStatusCode.Forbidden, settingsWithoutGrant.StatusCode);

		Assert.Contains(await ReadCategoriesAsync("Meeting"), item => item.Id == type.Id && item.Name == type.Name);
		Assert.DoesNotContain(await ReadCategoriesAsync("Event"), item => item.Id == type.Id);
		Assert.DoesNotContain(await ReadCategoriesAsync("Meeting"), item => item.Id == eventType.Id);

		var form = new SchoolScheduleInput
		{
			Id = Guid.NewGuid(), AcademicYearId = yearId, Kind = "Meeting", Title = "Staff planning",
			Category = eventType.Id.ToString(), StartLocal = start, EndLocal = start.AddHours(1),
			Venue = "Staff room", TimeZone = "UTC",
			People = [new(studentId, false, "Parents")]
		};
		using var wrongType = await Client.PostAsJsonAsync($"{schedules}/preview", form, JsonOptions);
		Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);
		var problem = await wrongType.Content.ReadFromJsonAsync<ProblemDetails>(JsonOptions);
		Assert.NotNull(problem);
		Assert.Equal("Choose an active category for this type.", problem.Detail);

		form.Category = type.Id.ToString();
		var preview = await PostAndReadAsync<SchoolSchedulePreview>($"{schedules}/preview", form);
		var scheduled = await PostAndReadAsync<SchoolScheduleDetail>($"{schedules}/save",
			new SchoolScheduleSave(form, true, preview.AudienceVersion, "Series", null));
		Assert.Equal(type.Id.ToString(), scheduled.Form.Category);
		using var deleteUsed = await Client.DeleteAsync($"{meetingTypes}/{type.Id}");
		Assert.Equal(HttpStatusCode.Conflict, deleteUsed.StatusCode);

		using var archive = await Client.PostAsJsonAsync($"{meetingTypes}/{type.Id}/archive",
			new CommunicationArchiveInput("Retired meeting type"), JsonOptions);
		archive.EnsureSuccessStatusCode();
		Assert.DoesNotContain(await ReadCategoriesAsync("Meeting"), item => item.Id == type.Id);
		using var archivedType = await Client.PostAsJsonAsync($"{schedules}/preview", form, JsonOptions);
		Assert.False(archivedType.IsSuccessStatusCode);
	}

	[Fact]
	public async Task School_schedule_accepts_a_multipart_attachment_before_the_draft_exists()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		var id = Guid.NewGuid();
		var bytes = "%PDF-1.4\n%%EOF"u8.ToArray();
		using var body = new MultipartFormDataContent();
		using var file = new ByteArrayContent(bytes);
		file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
		body.Add(file, "file", "meeting-notes.pdf");
		using var response = await Client.PostAsync(
			$"/api/communication/schedules/{id}/files?academicYearId={Factory.SeededAcademicYearId}", body);
		var json = await response.Content.ReadAsStringAsync();
		Assert.True(response.IsSuccessStatusCode, json);
		var attachment = await response.Content.ReadFromJsonAsync<SchoolScheduleAttachment>(JsonOptions);
		Assert.NotNull(attachment);
		Assert.Equal("meeting-notes.pdf", attachment.Name);
		Assert.Equal(bytes.LongLength, attachment.Size);
		Assert.False(string.IsNullOrWhiteSpace(attachment.Token));
	}

	[Theory]
	[InlineData("Series", true)]
	[InlineData("Following", true)]
	[InlineData("Occurrence", true)]
	[InlineData("Occurrence", false)]
	public async Task School_schedule_cancellation_appears_in_list_and_status_counts(string cancelScope, bool hasPast)
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		const string schedules = "/api/communication/schedules";
		var id = Guid.NewGuid();
		var yearId = Factory.SeededAcademicYearId;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.Parse(TestAuthHandler.TestUserId);
		var now = DateTimeOffset.UtcNow;
		var firstDay = now.UtcDateTime.Date.AddDays(hasPast ? -1 : 1).AddHours(10);
		var start = DateTime.SpecifyKind(firstDay, DateTimeKind.Unspecified);
		var title = $"Planning {id:N}";
		using (var serviceScope = Factory.Services.CreateScope())
		{
			var services = serviceScope.ServiceProvider;
			using var tenantScope = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>()
				.Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
			var entry = new SchoolSchedule(id, tenantId, yearId, userId, now);
			var state = new SchoolScheduleState
			{
				Form = new SchoolScheduleInput
				{
					Id = id, AcademicYearId = yearId, Title = title, Kind = "Meeting",
					StartLocal = start, EndLocal = start.AddHours(1), TimeZone = "UTC",
					Repeat = new SchoolScheduleRepeat { Frequency = "Daily", Interval = 2, EndMode = "After", Count = hasPast ? 2 : 1 }
				}
			};
			state.Save(entry);
			var db = await services.GetRequiredService<Volo.Abp.EntityFrameworkCore.IDbContextProvider<ShikshaMitraDbContext>>()
				.GetDbContextAsync();
			db.Add(entry);
			await unit.CompleteAsync();
		}

		var before = await Client.GetFromJsonAsync<SchoolScheduleDetail>($"{schedules}/{id}", JsonOptions);
		Assert.NotNull(before);
		using var response = await Client.PostAsJsonAsync($"{schedules}/{id}/cancel",
			new SchoolScheduleCancel(before.Form.Version!, cancelScope, cancelScope == "Series" ? null : before.Occurrence!.Key), JsonOptions);
		response.EnsureSuccessStatusCode();
		var detail = await Client.GetFromJsonAsync<SchoolScheduleDetail>($"{schedules}/{id}", JsonOptions);
		Assert.Equal("Cancelled", detail!.State);
		Assert.Empty(detail.Dates.Where(date => date.Start > now));
		if (hasPast) Assert.NotNull(detail.Occurrence);

		foreach (var status in new[] { "Scheduled", "Ongoing", "Completed", "Cancelled" })
		{
			var page = await Client.GetFromJsonAsync<SchoolScheduleWorkspaceResult>(
				$"{schedules}?academicYearId={yearId}&status={status}&search={id:N}", JsonOptions);
			Assert.NotNull(page);
			Assert.Equal(1, page.Counts["Cancelled"]);
			Assert.Equal(status == "Cancelled" ? 1 : 0, page.TotalCount);
		}
	}

	[Fact]
	public async Task School_schedule_counts_deliveries_for_displayed_occurrence_without_delivery_status_tabs()
	{
		await EnsureDefaultTestUserHasTenantWideScopeAsync();
		const string schedules = "/api/communication/schedules";
		var id = Guid.NewGuid();
		var yearId = Factory.SeededAcademicYearId;
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.Parse(TestAuthHandler.TestUserId);
		var now = DateTimeOffset.UtcNow;
		var start = DateTime.SpecifyKind(now.UtcDateTime.Date.AddDays(-1).AddHours(10), DateTimeKind.Unspecified);
		var priorKey = SchoolScheduleRecurrence.Key(start);
		var nextKey = SchoolScheduleRecurrence.Key(start.AddDays(2));
		var person = new SchoolScheduleInvitee(userId, userId, "Organizer", false) { Email = "organizer@example.test" };
		using (var serviceScope = Factory.Services.CreateScope())
		{
			var services = serviceScope.ServiceProvider;
			using var tenantScope = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(new AbpUnitOfWorkOptions { IsTransactional = true }, requiresNew: true);
			var entry = new SchoolSchedule(id, tenantId, yearId, userId, now);
			var state = new SchoolScheduleState
			{
				Form = new SchoolScheduleInput
				{
					Id = id, AcademicYearId = yearId, Title = $"Delivery counts {id:N}", Kind = "Event",
					StartLocal = start, EndLocal = start.AddHours(1), TimeZone = "UTC",
					Repeat = new SchoolScheduleRepeat { Frequency = "Daily", Interval = 2, EndMode = "After", Count = 2 }
				},
				Invitees = [person]
			};
			var invitation = new SchoolScheduleNotice("Invited", "Event", null, now.AddDays(-1), now.AddDays(-2), now.AddDays(1), [person],
				[CommunicationChannelType.InApp, CommunicationChannelType.Email], DirectInbox: true, DirectEmail: true)
				{ OccurrenceKeys = [priorKey, nextKey] };
			var attempts = SchoolScheduleDirectDelivery.Create(invitation, [person]);
			attempts.Single(row => row.Channel == CommunicationChannelType.InApp).Complete("Sent", null, now.AddDays(-2));
			attempts.Single(row => row.Channel == CommunicationChannelType.Email).Complete("Failed", "Rejected");
			var secondFailure = new SchoolScheduleDirectDelivery
			{
				Person = new(Guid.NewGuid(), null, "Synthetic Parent (Mother of Synthetic Child)", false, PortalAccountType: "guardian"),
				Channel = CommunicationChannelType.InApp
			};
			secondFailure.Complete("Failed", "No eligible In-App account");
			attempts.Add(secondFailure);
			var unknownAcceptance = new SchoolScheduleDirectDelivery
			{
				Person = new(Guid.NewGuid(), null, "Synthetic unconfirmed recipient", false),
				Channel = CommunicationChannelType.Email
			};
			unknownAcceptance.Complete("Failed", "Acceptance could not be confirmed", unknown: true);
			attempts.Add(unknownAcceptance);
			state.Notices[Guid.NewGuid().ToString("N")] = invitation with { DirectDeliveries = attempts };
			state.Notices[Guid.NewGuid().ToString("N")] = invitation with
			{
				Action = "Reminder", Key = priorKey, OccurrenceKeys = [priorKey], Expires = now.AddDays(-1),
				DirectDeliveries = SchoolScheduleDirectDelivery.Create(invitation, [person])
			};
			state.Save(entry);
			var db = await services.GetRequiredService<Volo.Abp.EntityFrameworkCore.IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			db.Add(entry);
			await unit.CompleteAsync();
		}
		var page = await Client.GetFromJsonAsync<SchoolScheduleWorkspaceResult>($"{schedules}?academicYearId={yearId}&status=Scheduled&search={id:N}", JsonOptions);
		var row = Assert.Single(page!.Items);
		Assert.Equal(nextKey, row.DeliveryOccurrenceKey);
		Assert.Equal(1, row.SentCount);
		Assert.Equal(3, row.FailedCount);
		Assert.Equal(0, row.SendingCount);
		Assert.False(page.Counts.ContainsKey("Failed"));
		Assert.False(page.Counts.ContainsKey("Sending"));
		var details = await Client.GetFromJsonAsync<SchoolScheduleDeliveryList>($"{schedules}/{id}/deliveries?academicYearId={yearId}&occurrenceKey={nextKey}&status=Failed", JsonOptions);
		Assert.Equal(3, details!.TotalCount);
		Assert.Equal(2, details.RetryableCount);
		Assert.All(details.Items, failed => Assert.Equal("Invited", failed.NotificationType));
		var guardian = Assert.Single(details.Items.Where(failed => failed.RecipientType == "ParentGuardian"));
		Assert.Equal("Synthetic Parent", guardian.RecipientName);
		Assert.Equal("Synthetic Child", guardian.StudentName);
		var childSearch = await Client.GetFromJsonAsync<SchoolScheduleDeliveryList>($"{schedules}/{id}/deliveries?academicYearId={yearId}&occurrenceKey={nextKey}&status=Failed&search=Synthetic%20Child", JsonOptions);
		Assert.Equal(guardian.Id, Assert.Single(childSearch!.Items).Id);
		var individual = details.Items.Single(failed => failed.RecipientName == "Organizer");
		var retryUrl = $"{schedules}/{id}/deliveries/retry";
		using var individualResponse = await Client.PostAsJsonAsync(retryUrl, new SchoolScheduleDeliveryRetry(yearId, nextKey, individual.Id), JsonOptions);
		individualResponse.EnsureSuccessStatusCode();
		Assert.Equal(1, await individualResponse.Content.ReadFromJsonAsync<int>(JsonOptions));

		using var repeatResponse = await Client.PostAsJsonAsync(retryUrl, new SchoolScheduleDeliveryRetry(yearId, nextKey, individual.Id), JsonOptions);
		repeatResponse.EnsureSuccessStatusCode();
		Assert.Equal(0, await repeatResponse.Content.ReadFromJsonAsync<int>(JsonOptions));

		using var bulkResponse = await Client.PostAsJsonAsync(retryUrl, new SchoolScheduleDeliveryRetry(yearId, nextKey, null), JsonOptions);
		bulkResponse.EnsureSuccessStatusCode();
		Assert.Equal(1, await bulkResponse.Content.ReadFromJsonAsync<int>(JsonOptions));

		var updated = await Client.GetFromJsonAsync<SchoolScheduleWorkspaceResult>($"{schedules}?academicYearId={yearId}&status=Scheduled&search={id:N}", JsonOptions);
		var updatedRow = Assert.Single(updated!.Items);
		Assert.Equal(2, updatedRow.SendingCount);
		Assert.Equal(1, updatedRow.SentCount);
		Assert.Equal(1, updatedRow.FailedCount);
		var remaining = await Client.GetFromJsonAsync<SchoolScheduleDeliveryList>($"{schedules}/{id}/deliveries?academicYearId={yearId}&occurrenceKey={nextKey}&status=Failed", JsonOptions);
		Assert.Equal(0, remaining!.RetryableCount);
		Assert.False(Assert.Single(remaining.Items).CanRetry);
	}

	private async Task<(Guid StudentId, Guid AcademicYearId)> CreateStudentWithParentContactAsync(
		string firstName = "Comm", DateTime? scheduleDate = null)
	{
		using var scope = Factory.Services.CreateScope();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var uowManager = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>();
		var studentRepository = scope.ServiceProvider.GetRequiredService<IStudentRepository>();
		var dbContext = scope.ServiceProvider.GetRequiredService<ShikshaMitraDbContext>();

		using (currentTenant.Change(tenantId))
		using (var uow = uowManager.Begin(new AbpUnitOfWorkOptions(), requiresNew: true))
		{
			var placements =
				from year in dbContext.Set<AcademicYear>()
				join board in dbContext.Set<EducationBoard>() on year.Id equals board.AcademicYearId
				join medium in dbContext.Set<EducationMedium>() on board.Id equals medium.EducationBoardId
				join stage in dbContext.Set<EducationMediumStage>() on medium.Id equals stage.EducationMediumId
				join standard in dbContext.Set<Standard>() on stage.Id equals standard.EducationMediumStageId
				join division in dbContext.Set<Division>() on standard.Id equals division.StandardId
				select new
				{
					AcademicYearId = year.Id, year.StartDate, year.EndDate, BoardId = board.Id,
					MediumId = medium.Id, StageId = stage.Id, StandardId = standard.Id, DivisionId = division.Id
				};
			var placement = scheduleDate is { } date
				? await placements.Where(row => row.StartDate <= date.Date && row.EndDate >= date.Date)
					.OrderBy(row => row.DivisionId).FirstAsync()
				: await placements.SingleAsync(row => row.DivisionId == Factory.SeededDivisionId);
			var studentId = Guid.NewGuid();
			var student = Student.CreateDirectRegistration(
				studentId,
				tenantId,
				firstName,
				null,
				"Parent",
				placement.AcademicYearId,
				placement.BoardId,
				placement.MediumId,
				placement.StageId,
				placement.StandardId,
				placement.DivisionId,
				DateTimeOffset.UtcNow.AddYears(-10),
				GenderEnum.Female,
				primaryContactNo: $"+91{RandomNumberGenerator.GetInt32(700000000, 999999999)}",
				email: $"commparent{Guid.NewGuid():N}@example.test");
			if (scheduleDate.HasValue)
				student.ChangeStatus(StudentLifeCycleStatusEnum.Enrolled);

			await studentRepository.InsertAsync(student, autoSave: false);
			await uow.CompleteAsync();

			return (studentId, placement.AcademicYearId);
		}
	}
}
