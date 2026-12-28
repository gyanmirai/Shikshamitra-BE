using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Infrastructure.Auth;
using Volo.Abp.Application.Dtos;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.Communication;

public partial class NotificationSelfApi_Tests
{
	[Fact]
	public async Task Family_suggestion_history_is_owned_and_anonymous_to_staff_projections()
	{
		var parentId = await CreatePersonalUserAsync();
		var unrelatedId = await CreatePersonalUserAsync();
		var parentStudentId = await SeedLinkedStudentAsync(parentId, "guardian", "mother");
		await SeedLinkedStudentAsync(unrelatedId, "guardian", "mother");
		await ConfirmFamilyAccountsAsync(parentId, unrelatedId);
		using var parent = CreateClientAs(parentId);
		using var unrelated = CreateClientAs(unrelatedId);
		var request = new FamilySuggestionInput
		{
			RequestId = Guid.NewGuid(), Scope = "School", Title = "Anonymous feedback",
			Description = "Extend library opening hours", Visibility = "Private"
		};
		using var created = await parent.PostAsJsonAsync("/api/communication/suggestions", request);
		created.EnsureSuccessStatusCode();
		var result = (await created.Content.ReadFromJsonAsync<FamilySuggestionDto>(JsonOptions))!;
		Assert.Null(result.SenderName);
		using var repeated = await parent.PostAsJsonAsync("/api/communication/suggestions", request);
		repeated.EnsureSuccessStatusCode();
		Assert.Equal(result.Id, (await repeated.Content.ReadFromJsonAsync<FamilySuggestionDto>(JsonOptions))!.Id);
		request.Title = "Conflicting feedback";
		using var conflict = await parent.PostAsJsonAsync("/api/communication/suggestions", request);
		Assert.False(conflict.IsSuccessStatusCode);
		var mine = await parent.GetFromJsonAsync<PagedResultDto<FamilySuggestionDto>>("/api/communication/suggestions/me", JsonOptions);
		Assert.Equal("Anonymous feedback", Assert.Single(mine!.Items.Where(x => x.Id == result.Id)).Title);
		using var denied = await unrelated.GetAsync($"/api/communication/suggestions/me/{result.Id}");
		Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
		using var queue = await parent.GetAsync("/api/communication/suggestions/queue");
		Assert.Equal(HttpStatusCode.Forbidden, queue.StatusCode);

		const string route = "/api/communication/suggestions/queue";
		var feedback = new FamilySuggestionFeedbackInput { Feedback = "Thank you for your suggestion." };
		using var deniedReply = await parent.PostAsJsonAsync($"{route}/{result.Id}/feedback", feedback);
		Assert.Equal(HttpStatusCode.Forbidden, deniedReply.StatusCode);
		using var staff = CreateClientAs(Guid.Parse(TestAuthHandler.TestUserId));
		var suggestions = await staff.GetFromJsonAsync<PagedResultDto<FamilySuggestionDto>>(
			$"{route}?scope=School&search=Anonymous%20feedback", JsonOptions);
		Assert.Null(Assert.Single(suggestions!.Items.Where(x => x.Id == result.Id)).SenderName);
		using var sent = await staff.PostAsJsonAsync($"{route}/{result.Id}/feedback", feedback);
		sent.EnsureSuccessStatusCode();
		using var retried = await staff.PostAsJsonAsync($"{route}/{result.Id}/feedback", feedback);
		retried.EnsureSuccessStatusCode();
		var returned = await parent.GetFromJsonAsync<FamilySuggestionDto>($"/api/communication/suggestions/me/{result.Id}", JsonOptions);
		Assert.Equal(feedback.Feedback, returned!.Feedback);

		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			db.Add(NotificationInboxItem.ForTransportRequestMessage(Guid.NewGuid(), tenantId, parentId,
				parentStudentId, Guid.NewGuid(), "guardian", "/transport"));
			await uow.CompleteAsync();
		}

		// A notice from another direct source must neither hide feedback nor disclose a missing transport request.
		var inbox = await parent.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(
			$"{Route}/inbox?category={NotificationInboxItem.SuggestionFeedbackSource}", JsonOptions);
		Assert.Equal(feedback.Feedback, Assert.Single(inbox!.Items.Where(x => x.Title == "Feedback: Anonymous feedback")).Body);
		var transportInbox = await parent.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(
			$"{Route}/inbox?category={NotificationInboxItem.TransportRequestMessageSource}", JsonOptions);
		Assert.Empty(transportInbox!.Items);
		var otherInbox = await unrelated.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>(
			$"{Route}/inbox?category={NotificationInboxItem.SuggestionFeedbackSource}", JsonOptions);
		Assert.Empty(otherInbox!.Items);
	}

	[Fact]
	public async Task Student_cannot_create_appointment_or_access_parent_history()
	{
		var account = await CreatePersonalUserAsync();
		var student = await SeedLinkedStudentAsync(account, "student", "self");
		await ConfirmFamilyAccountsAsync(account);
		using var client = CreateClientAs(account);
		using var response = await client.GetAsync("/api/communication/appointments/me");
		Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
		using var create = await client.PostAsJsonAsync("/api/communication/appointments", new FamilyAppointmentInput
		{
			StudentId = student, TeacherId = Guid.NewGuid(), Reason = "Discuss lesson",
			StartAt = DateTimeOffset.UtcNow.AddDays(1), DurationMinutes = 20
		});
		// A student account cannot create even when its placement is missing or unlinked.
		Assert.False(create.IsSuccessStatusCode);
	}

	[Theory]
	[InlineData("Approved", null)]
	[InlineData("Declined", "Unavailable")]
	public async Task Designated_teacher_decision_reaches_the_requesting_parent(string decision, string? reason)
	{
		var requester = await CreatePersonalUserAsync();
		var outsider = await CreatePersonalUserAsync();
		var student = await SeedLinkedStudentAsync(requester, "guardian", "mother");
		await ConfirmFamilyAccountsAsync(requester);
		var appointmentId = Guid.NewGuid();
		var teacherAccount = Guid.Parse(TestAuthHandler.TestUserId);
		using (var scope = Factory.Services.CreateScope())
		{
			var services = scope.ServiceProvider;
			var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(tenantId);
			using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			var teacher = await db.Set<Employee>().SingleAsync(x => x.UserId == teacherAccount && x.TenantId == tenantId);
			var now = DateTimeOffset.UtcNow;
			db.Add(new FamilyAppointment(appointmentId, tenantId, student, requester, teacher.Id,
				teacher.EmployeeName, "Discuss progress", now.AddDays(decision == "Approved" ? 31 : 32), 20, now));
			await uow.CompleteAsync();
		}

		const string route = "/api/communication/appointments";
		var input = new FamilyAppointmentDecisionInput { Decision = decision, DeclineReason = reason };
		using var other = CreateClientAs(outsider);
		using var denied = await other.PostAsJsonAsync($"{route}/{appointmentId}/decision", input);
		Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
		using var teacherClient = CreateClientAs(teacherAccount);
		using var decided = await teacherClient.PostAsJsonAsync($"{route}/{appointmentId}/decision", input);
		decided.EnsureSuccessStatusCode();
		using var parent = CreateClientAs(requester);
		var result = await parent.GetFromJsonAsync<FamilyAppointmentDto>($"{route}/me/{appointmentId}", JsonOptions);
		Assert.Equal(decision, result!.Status);
		Assert.Equal(reason, result.DeclineReason);
		var inbox = await parent.GetFromJsonAsync<PagedResultDto<NotificationInboxItemDto>>($"{Route}/inbox", JsonOptions);
		var notice = Assert.Single(inbox!.Items.Where(x => x.SourceId == appointmentId));
		Assert.Equal(NotificationInboxItem.AppointmentSource, notice.SourceType);
		Assert.Equal(student, notice.StudentId);
		Assert.Equal($"/communication/appointments?appointmentId={appointmentId:D}", notice.RelativeLink);
	}

	private async Task ConfirmFamilyAccountsAsync(params Guid[] ids)
	{
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		using var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		foreach (var user in await db.Set<IdentityUser>().Where(x => Enumerable.Contains(ids, x.Id)).ToListAsync())
			user.SetEmailConfirmed(true);
		await uow.CompleteAsync();
	}
}

