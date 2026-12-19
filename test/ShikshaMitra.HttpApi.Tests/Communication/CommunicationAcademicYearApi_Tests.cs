using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Controllers.Communication;
using ShikshaMitra.Groups;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Onboarding.AcademicYears;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

[Collection(ApiTestCollection.Name)]
public class CommunicationAcademicYearApi_Tests(ShikshaMitraApiTestFactory factory) : ShikshaMitraApiTestBase(factory)
{
	[Fact]
	public async Task Announcement_list_and_audience_lookups_reject_an_unknown_academic_year()
	{
		var yearId = Guid.NewGuid();

		using var announcements = await Client.GetAsync($"/api/announcements?academicYearId={yearId}");
		using var worklist = await Client.GetAsync($"/api/announcements/worklist?academicYearId={yearId}");
		using var students = await Client.GetAsync($"/api/communication/campaigns/audience/students?academicYearId={yearId}");

		announcements.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		worklist.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		students.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var groups = await Client.GetAsync($"/api/communication/campaigns/audience/groups?academicYearId={yearId}");
		groups.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task Worklists_filter_academic_audiences_before_counting_and_paging()
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var marker = Guid.NewGuid().ToString("N");
		Guid yearId;
		Guid boardId;
		Guid mediumId;
		Guid classId;
		Guid divisionId;
		Guid firstMatch;
		Guid secondMatch;
		Guid groupId;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var years = services.GetRequiredService<IAcademicYearRepository>();
			var year = await services.GetRequiredService<AcademicYearManager>()
				.CreateAsync("Worklist " + marker, new DateTime(2090, 1, 1), new DateTime(2090, 12, 31));
			yearId = (await years.InsertAsync(year, autoSave: true)).Id;
			Task<T> SaveAsync<T>(T entity) where T : class, IEntity<Guid> =>
				services.GetRequiredService<IRepository<T, Guid>>().InsertAsync(entity, autoSave: true);
			var board = await SaveAsync(await services.GetRequiredService<EducationBoardManager>()
				.CreateAsync(yearId, EducationBoardType.CBSE, new DateTime(2090, 1, 1), new DateTime(2090, 12, 31)));
			boardId = board.Id;
			mediumId = (await SaveAsync(await services.GetRequiredService<EducationMediumManager>()
				.CreateAsync(boardId, "English"))).Id;
			var stageId = (await SaveAsync(await services.GetRequiredService<EducationMediumStageManager>()
				.CreateAsync(mediumId, "Primary"))).Id;
			classId = (await SaveAsync(await services.GetRequiredService<StandardManager>()
				.CreateAsync(stageId, "Class 1", 6, null))).Id;
			var divisionManager = services.GetRequiredService<DivisionManager>();
			divisionId = (await SaveAsync(await divisionManager.CreateAsync(classId, "A", 30))).Id;
			var otherDivisionId = (await SaveAsync(await divisionManager.CreateAsync(classId, "B", 30))).Id;

			var campaigns = services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>();
			async Task<Guid> AddAsync(string title, Guid targetDivision, CommunicationCampaignStatus status, DateTimeOffset? dueAt = null)
			{
				var campaign = new CommunicationCampaign(Guid.NewGuid(), tenantId)
				{
					AcademicYearId = yearId,
					CampaignType = "Announcement",
					Title = title,
					Status = status,
					DueAt = dueAt,
					AudienceDefinitionJson = JsonSerializer.Serialize(new CommunicationAudienceDefinitionDto
					{
						AutoGroup = new AnnouncementAutoAudienceDto
						{
							Roles = ["Students"],
							BoardIds = [boardId],
							MediumIds = [mediumId],
							OrganizationIds = [stageId],
							ClassIds = [classId],
							DivisionIds = [targetDivision],
						},
					}, JsonOptions),
				};
				return (await campaigns.InsertAsync(campaign, autoSave: true)).Id;
			}

			firstMatch = await AddAsync("Excursion briefing", divisionId, CommunicationCampaignStatus.Draft);
			secondMatch = await AddAsync("Excursion reminder", divisionId, CommunicationCampaignStatus.Draft);
			await AddAsync("Excursion update", divisionId, CommunicationCampaignStatus.Sent, DateTimeOffset.UtcNow.AddDays(-1));
			await AddAsync("Excursion cancelled", divisionId, CommunicationCampaignStatus.Cancelled);
			await AddAsync("Another briefing", divisionId, CommunicationCampaignStatus.Draft);
			await AddAsync("Other Excursion", otherDivisionId, CommunicationCampaignStatus.Draft);
			var group = Group.Create(Guid.NewGuid(), tenantId, yearId, "Division A", null);
			group.SetRuleBasedDivisionIds([divisionId]);
			groupId = (await SaveAsync(group)).Id;
			var otherGroup = Group.Create(Guid.NewGuid(), tenantId, yearId, "Division B", null);
			otherGroup.SetRuleBasedDivisionIds([otherDivisionId]);
			await SaveAsync(otherGroup);
			await uow.CompleteAsync();
		}

		var scopeQuery = $"academicYearId={yearId}&boardId={boardId}&mediumId={mediumId}&classId={classId}&divisionId={divisionId}";
		var query = $"/api/announcements/worklist?{scopeQuery}&status=Draft&search=Excursion&maxResultCount=1";
		var firstPage = await Client.GetFromJsonAsync<AnnouncementWorklistResult>(query, JsonOptions);
		var secondPage = await Client.GetFromJsonAsync<AnnouncementWorklistResult>($"{query}&skipCount=1", JsonOptions);

		firstPage!.TotalCount.ShouldBe(2);
		firstPage.Counts["All"].ShouldBe(3);
		firstPage.Counts["Draft"].ShouldBe(2);
		firstPage.Counts["Completed"].ShouldBe(1);
		firstPage.Counts["Deleted"].ShouldBe(1);
		var actualIds = new[] { firstPage.Items.Single().Id, secondPage!.Items.Single().Id };
		actualIds.Order().ShouldBe(new[] { firstMatch, secondMatch }.Order());

		var groups = await Client.GetFromJsonAsync<JsonElement>($"/api/groups?{scopeQuery}", JsonOptions);
		groups.GetProperty("totalCount").GetInt32().ShouldBe(1);
		groups.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(groupId);
	}

	[Fact]
	public async Task Announcement_management_matches_the_current_users_board_and_medium_scope()
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.NewGuid();
		Guid yearId, boardId, englishId, otherMediumId, allowedId, deniedId, broadId, schoolWideId, mixedId, mixedGroupAnnouncementId, deniedGroupAnnouncementId, localGroupId;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			Task<T> SaveAsync<T>(T entity) where T : class, IEntity<Guid> =>
				services.GetRequiredService<IRepository<T, Guid>>().InsertAsync(entity, autoSave: true);
			var year = await services.GetRequiredService<AcademicYearManager>()
				.CreateAsync("Scoped " + userId.ToString("N"), new DateTime(2092, 1, 1), new DateTime(2092, 12, 31));
			yearId = (await services.GetRequiredService<IAcademicYearRepository>().InsertAsync(year, autoSave: true)).Id;
			boardId = (await SaveAsync(await services.GetRequiredService<EducationBoardManager>()
				.CreateAsync(yearId, EducationBoardType.CBSE, new DateTime(2092, 1, 1), new DateTime(2092, 12, 31)))).Id;
			var mediumManager = services.GetRequiredService<EducationMediumManager>();
			englishId = (await SaveAsync(await mediumManager.CreateAsync(boardId, "English"))).Id;
			otherMediumId = (await SaveAsync(await mediumManager.CreateAsync(boardId, "Hindi"))).Id;
			var stageManager = services.GetRequiredService<EducationMediumStageManager>();
			var englishStage = await SaveAsync(await stageManager.CreateAsync(englishId, "Primary"));
			var hindiStage = await SaveAsync(await stageManager.CreateAsync(otherMediumId, "Primary"));
			var standards = services.GetRequiredService<StandardManager>();
			var englishClass = await SaveAsync(await standards.CreateAsync(englishStage.Id, "Class 1", 6, null));
			var hindiClass = await SaveAsync(await standards.CreateAsync(hindiStage.Id, "Class 1", 6, null));
			var divisions = services.GetRequiredService<DivisionManager>();
			var englishDivision = await SaveAsync(await divisions.CreateAsync(englishClass.Id, "A", 30));
			var hindiDivision = await SaveAsync(await divisions.CreateAsync(hindiClass.Id, "A", 30));
			await SaveAsync(new IdentityUser(userId, userId.ToString("N"), userId.ToString("N") + "@example.test", tenantId));
			await SaveAsync(new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: userId,
				academicYearId: yearId, educationBoardId: boardId, educationMediumId: englishId));

			async Task<Guid> SaveAnnouncementAsync(Guid? mediumId, bool schoolWide = false, bool multiMedium = false)
			{
				var campaign = new CommunicationCampaign(Guid.NewGuid(), tenantId)
				{
					AcademicYearId = yearId,
					CampaignType = "Announcement",
					Title = "Scope regression",
					Status = CommunicationCampaignStatus.Draft,
					AudienceDefinitionJson = JsonSerializer.Serialize(new CommunicationAudienceDefinitionDto
					{
						AutoGroup = new AnnouncementAutoAudienceDto
						{
							Roles = ["Students"], BoardIds = schoolWide ? [] : [boardId],
							MediumIds = multiMedium ? [englishId, otherMediumId] : mediumId is { } medium ? [medium] : []
						}
					}, JsonOptions)
				};
				return (await SaveAsync(campaign)).Id;
			}
			allowedId = await SaveAnnouncementAsync(englishId);
			deniedId = await SaveAnnouncementAsync(otherMediumId);
			broadId = await SaveAnnouncementAsync(null);
			schoolWideId = await SaveAnnouncementAsync(null, schoolWide: true);
			mixedId = await SaveAnnouncementAsync(null, multiMedium: true);

			async Task<Guid> SaveGroupAsync(string name, params Guid[] targetDivisions)
			{
				var group = Group.Create(Guid.NewGuid(), tenantId, yearId, name, null);
				group.SetRuleBasedDivisionIds(targetDivisions.ToList());
				return (await SaveAsync(group)).Id;
			}
			async Task<Guid> SaveGroupAnnouncementAsync(Guid groupId)
			{
				var campaign = new CommunicationCampaign(Guid.NewGuid(), tenantId)
				{
					AcademicYearId = yearId, AcademicMediumId = englishId, CampaignType = "Announcement",
					Title = "Saved group scope regression",
					Status = CommunicationCampaignStatus.Draft,
					AudienceDefinitionJson = JsonSerializer.Serialize(new CommunicationAudienceDefinitionDto
					{
						AnnouncementAudienceMode = "CustomGroup", GroupIds = [groupId]
					}, JsonOptions)
				};
				return (await SaveAsync(campaign)).Id;
			}
			localGroupId = await SaveGroupAsync("English only", englishDivision.Id);
			mixedGroupAnnouncementId = await SaveGroupAnnouncementAsync(
				await SaveGroupAsync("Shared group", englishDivision.Id, hindiDivision.Id));
			deniedGroupAnnouncementId = await SaveGroupAnnouncementAsync(
				await SaveGroupAsync("Hindi only", hindiDivision.Id));
			await uow.CompleteAsync();
		}

		using var restricted = CreateClientAs(userId);
		restricted.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
		var yearQuery = $"academicYearId={yearId}";
		var worklist = await restricted.GetFromJsonAsync<AnnouncementWorklistResult>(
			$"/api/announcements/worklist?{yearQuery}&status=Draft", JsonOptions);
		worklist!.TotalCount.ShouldBe(5);
		worklist.Counts["Draft"].ShouldBe(5);
		worklist.Items.Select(item => item.Id).Order().ShouldBe(new[] { allowedId, broadId, schoolWideId, mixedId, mixedGroupAnnouncementId }.Order());
		worklist.Items.Single(item => item.Id == allowedId).CanManageAnnouncement.ShouldBeTrue();
		worklist.Items.Where(item => item.Id != allowedId).ShouldAllBe(item => !item.CanManageAnnouncement);
		using var accessible = await restricted.GetAsync($"/api/announcements/{allowedId}?{yearQuery}");
		accessible.StatusCode.ShouldBe(HttpStatusCode.OK);
		using var denied = await restricted.GetAsync($"/api/announcements/{deniedId}?{yearQuery}");
		denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var broad = await restricted.GetAsync($"/api/announcements/{broadId}?{yearQuery}");
		broad.StatusCode.ShouldBe(HttpStatusCode.OK);
		var broadDetails = await broad.Content.ReadFromJsonAsync<CommunicationCampaignDto>(JsonOptions);
		broadDetails!.CanManageAnnouncement.ShouldBeFalse();
		using var deniedGroup = await restricted.GetAsync($"/api/announcements/{deniedGroupAnnouncementId}?{yearQuery}");
		deniedGroup.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		var groupOptions = await restricted.GetFromJsonAsync<JsonElement>($"/api/communication/campaigns/audience/groups?{yearQuery}", JsonOptions);
		groupOptions.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(localGroupId);
		foreach (var id in new[] { deniedId, broadId, schoolWideId, mixedId, mixedGroupAnnouncementId, deniedGroupAnnouncementId })
		{
			using var deletion = await restricted.DeleteAsync($"/api/announcements/{id}?{yearQuery}");
			deletion.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
			using var publish = await restricted.PutAsync($"/api/announcements/{id}/publish?{yearQuery}", null);
			publish.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		}

		var outsideAudience = new AnnouncementAutoAudienceDto { Roles = ["Students"], BoardIds = [boardId], MediumIds = [otherMediumId] };
		using var deniedCreate = await restricted.PostAsJsonAsync($"/api/announcements?{yearQuery}", new LegacyCampaignDraftDto
		{ Title = "Outside scope", AudienceMode = "AutoGroup", AutoGroup = outsideAudience }, JsonOptions);
		deniedCreate.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		using var deniedUpdate = await restricted.PutAsJsonAsync($"/api/announcements?{yearQuery}", new LegacyCampaignDraftDto
		{ Id = allowedId, Title = "Outside scope", AudienceMode = "AutoGroup", AutoGroup = outsideAudience }, JsonOptions);
		deniedUpdate.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}

	[Fact]
	public async Task Omitting_the_year_does_not_expose_another_year_or_unresolved_legacy_campaigns()
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var userId = Guid.NewGuid();
		var match = "Communication year " + userId.ToString("N")[..12];
		Guid accessibleYearId;
		Guid accessibleCampaignId;
		Guid accessibleReplyId;
		Guid hiddenReplyId;
		Guid hiddenCampaignId;
		Guid hiddenYearId;
		Guid legacyCampaignId;
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var years = services.GetRequiredService<IAcademicYearRepository>();
			var manager = services.GetRequiredService<AcademicYearManager>();
			var accessibleYear = await years.InsertAsync(await manager.CreateAsync("Allowed " + match,
				new DateTime(2080, 1, 1), new DateTime(2080, 12, 31)), autoSave: true);
			var hiddenYear = await years.InsertAsync(await manager.CreateAsync("Denied " + match,
				new DateTime(2081, 1, 1), new DateTime(2081, 12, 31)), autoSave: true);
			await services.GetRequiredService<IRepository<IdentityUser, Guid>>()
				.InsertAsync(new IdentityUser(userId, userId.ToString("N"), userId.ToString("N") + "@example.test", tenantId), autoSave: true);
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>()
				.InsertAsync(new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: userId, academicYearId: accessibleYear.Id), autoSave: true);

			var campaigns = services.GetRequiredService<IRepository<CommunicationCampaign, Guid>>();
			async Task<Guid> SaveCampaignAsync(Guid? yearId)
			{
				var campaign = new CommunicationCampaign(Guid.NewGuid(), tenantId)
				{
					AcademicYearId = yearId,
					CampaignType = "Announcement",
					Title = match,
					Body = "Test announcement"
				};
				return (await campaigns.InsertAsync(campaign, autoSave: true)).Id;
			}
			accessibleYearId = accessibleYear.Id;
			accessibleCampaignId = await SaveCampaignAsync(accessibleYearId);
			hiddenYearId = hiddenYear.Id;
			hiddenCampaignId = await SaveCampaignAsync(hiddenYearId);
			legacyCampaignId = await SaveCampaignAsync(null);

			var replyRepository = services.GetRequiredService<IRepository<CommunicationReply, Guid>>();
			async Task<Guid> SaveReplyAsync(Guid campaignId)
			{
				var reply = new CommunicationReply(Guid.NewGuid(), tenantId)
				{ CampaignId = campaignId, FromAddress = "test@example.test", Body = match };
				return (await replyRepository.InsertAsync(reply, autoSave: true)).Id;
			}
			accessibleReplyId = await SaveReplyAsync(accessibleCampaignId);
			hiddenReplyId = await SaveReplyAsync(hiddenCampaignId);
			await uow.CompleteAsync();
		}

		using var restricted = CreateClientAs(userId);
		restricted.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "Teacher");
		using var list = await restricted.GetAsync($"/api/announcements?search={Uri.EscapeDataString(match)}");
		list.StatusCode.ShouldBe(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
		var page = await list.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid())
			.ShouldHaveSingleItem().ShouldBe(accessibleCampaignId);
		using var hidden = await restricted.GetAsync($"/api/announcements/{hiddenCampaignId}");
		using var unresolved = await restricted.GetAsync($"/api/announcements/{legacyCampaignId}");
		using var inaccessiblePublish = await restricted.PutAsync($"/api/announcements/{hiddenCampaignId}/publish", null);
		using var staleDetails = await restricted.GetAsync($"/api/announcements/{accessibleCampaignId}?academicYearId={hiddenYearId}");
		using var stalePublish = await restricted.PutAsync($"/api/announcements/{accessibleCampaignId}/publish?academicYearId={hiddenYearId}", null);
		using var staleDelete = await restricted.DeleteAsync($"/api/announcements/{accessibleCampaignId}?academicYearId={hiddenYearId}");
		hidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		unresolved.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		inaccessiblePublish.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		staleDetails.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		stalePublish.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		staleDelete.StatusCode.ShouldBe(HttpStatusCode.NotFound);

		using var inbox = await restricted.GetAsync($"/api/communication/replies?academicYearId={accessibleYearId}");
		inbox.StatusCode.ShouldBe(HttpStatusCode.OK, await inbox.Content.ReadAsStringAsync());
		var replies = await inbox.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
		replies.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid())
			.ShouldHaveSingleItem().ShouldBe(accessibleReplyId);
		using var hiddenAssignment = await restricted.PutAsJsonAsync(
			$"/api/communication/replies/{hiddenReplyId}/assign?academicYearId={accessibleYearId}",
			new AssignCommunicationReplyDto { AssignedDepartment = "Test" });
		hiddenAssignment.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

		using var noYearPreview = await restricted.PostAsJsonAsync("/api/communication/campaigns/audience/preview",
			new CommunicationAudienceDefinitionDto());
		using var scopedPreview = await restricted.PostAsJsonAsync(
			$"/api/communication/campaigns/audience/preview?academicYearId={accessibleYearId}",
			new CommunicationAudienceDefinitionDto());
		noYearPreview.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		scopedPreview.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	public void Compatibility_requests_keep_the_requested_academic_year_and_student_ids()
	{
		var yearId = Guid.NewGuid();
		var studentId = Guid.NewGuid();
		var list = new LegacyCommunicationListRequest { AcademicYearId = yearId }.ToCampaignRequest("Announcement");
		var draft = new LegacyCampaignDraftDto { StudentIds = [studentId] }.ToCampaignInput(null, "Announcement", yearId);

		list.AcademicYearId.ShouldBe(yearId);
		draft.AcademicYearId.ShouldBe(yearId);
		draft.AudienceDefinition.StudentIds.ShouldHaveSingleItem().ShouldBe(studentId);
		draft.AcademicMediumId.ShouldBeNull();
	}
}
