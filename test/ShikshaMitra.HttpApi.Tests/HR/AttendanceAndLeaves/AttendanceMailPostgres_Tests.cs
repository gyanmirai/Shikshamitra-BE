using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using MailKit.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShikshaMitra.Academic.Notifications;
using ShikshaMitra.BackgroundWorkers;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.HR.AttendanceAndLeaves.NotificationHistories;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Emailing.Smtp;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.MailKit;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;
using Xunit.Abstractions;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

[Collection(ApiTestCollection.Name)]
public partial class AttendanceMailPostgres_Tests(ITestOutputHelper output)
{
	[PayrollPostgresFact]
	public async Task Recorded_attendance_dispatches_only_once_to_the_current_staff_login()
	{
		await using var mailbox = new LoopbackSmtpMailbox();
		using var host = new DeliveryFactory(mailbox.Configuration);
		await new Scenario(host).VerifyAsync(mailbox, output);
	}

	private sealed class DeliveryFactory(ISmtpEmailSenderConfiguration smtp) : PayrollPostgresTestFactory
	{
		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			ConfigureMailbox(builder, smtp);
		}
	}

	private static void ConfigureMailbox(IWebHostBuilder builder, ISmtpEmailSenderConfiguration smtp) =>
		builder.ConfigureTestServices(services =>
		{
			services.Replace(ServiceDescriptor.Singleton(smtp));
			services.PostConfigure<AbpMailKitOptions>(options => options.SecureSocketOption = SecureSocketOptions.None);
		});

	private sealed partial class Scenario(DeliveryFactory host) : AttendanceApiTestBase(host)
	{
		private const string Settings = "/api/attendance/automated-notifications";
		private const string History = "/api/attendance/notifications";
		public async Task VerifyAsync(LoopbackSmtpMailbox mailbox, ITestOutputHelper output)
		{
			await EnsureDefaultTestUserHasTenantWideScopeAsync();
			var date = SeededAttendanceCalendar.WorkingDay;
			var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "MailTest",
				dateOfJoining: date.AddDays(-10).ToDateTime(TimeOnly.MinValue));
			await EmployeeTestHelper.SetActiveStatusForTestAsync(Factory, employee.Id);
			await AssignCapturePolicyAsync(employee.Id, date, AttendanceCaptureMode.ManualStatus);
			var input = new AutomatedNotificationsSettingsDto
			{
				EmployeeAttendanceStatusType = EmployeeAttendanceStatusType.Present,
				NotificationMethods = [NotificationMethodType.Email]
			};
			using var enabled = await Client.PostAsJsonAsync(Settings, input, JsonOptions);
			enabled.StatusCode.ShouldBe(HttpStatusCode.Created, await enabled.Content.ReadAsStringAsync());
			var rule = (await enabled.Content.ReadFromJsonAsync<AutomatedNotificationsSettingsDto>(JsonOptions))!;
			using var repeated = await Client.PostAsJsonAsync(Settings, input, JsonOptions);
			(await repeated.Content.ReadFromJsonAsync<AutomatedNotificationsSettingsDto>(JsonOptions))!.Id.ShouldBe(rule.Id);
			await MarkAsync(employee.Id, date);
			await MarkAsync(employee.Id, date);
			var page = (await Client.GetFromJsonAsync<PagedResultDto<NotificationInfoDto>>(History, JsonOptions))!;
			page.TotalCount.ShouldBe(1);
			page.Items.Single().DeliveryStatus.ShouldBe("PENDING");
			mailbox.Accepted.Clear();
			using var attached = new AttachedFactory();
			using var peer = attached.WithWebHostBuilder(builder => ConfigureMailbox(builder, mailbox.Configuration));
			var second = peer.Services;
			await CheckBacklogAsync(second, date, output);
			(await FindAsync(date)).DeliveryStatus.ShouldBe("ACCEPTED");
			var sent = mailbox.Accepted.Single();
			sent.Message.Subject.ShouldBe("Staff attendance update");
			sent.Recipient.ShouldBe(employee.Email);

			var temporary = date.AddDays(1);
			await MarkAsync(employee.Id, temporary);
			mailbox.RecipientRejections[sent.Recipient] = "450 Temporary mailbox rejection";
			await RunAsync();
			var waiting = await FindAsync(temporary);
			waiting.DeliveryStatus.ShouldBe("PENDING");
			await MakeRetryDueAsync(waiting.Id);
			mailbox.RecipientRejections.Clear();
			await CheckQueueHandoffAsync(temporary, mailbox, second);
			await RunAsync(second);
			(await FindAsync(temporary)).DeliveryStatus.ShouldBe("ACCEPTED");
			mailbox.Accepted.Count.ShouldBe(2);

			var permanent = date.AddDays(2);
			await MarkAsync(employee.Id, permanent);
			mailbox.RecipientRejections[sent.Recipient] = "550 Mailbox unavailable";
			await RunAsync();
			(await FindAsync(permanent)).DeliveryStatus.ShouldBe("FAILED");
			mailbox.RecipientRejections.Clear();

			var corrected = date.AddDays(5);
			await MarkAsync(employee.Id, corrected);
			await MarkAsync(employee.Id, corrected, "ABSENT");
			await RunAsync();
			(await FindAsync(corrected)).DeliveryStatus.ShouldBe("CANCELLED");

			var cancelled = date.AddDays(7);
			await MarkAsync(employee.Id, cancelled);
			using var disabled = await Client.DeleteAsync($"{Settings}/{rule.Id}");
			disabled.EnsureSuccessStatusCode();
			using var reenabled = await Client.PostAsJsonAsync(Settings, input, JsonOptions);
			reenabled.EnsureSuccessStatusCode();
			await RunAsync(second);
			(await FindAsync(cancelled)).DeliveryStatus.ShouldBe("CANCELLED");

			// A single locked group can include two live sends and a mark corrected in between.
			await MarkAsync(employee.Id, date.AddDays(9));
			await MarkAsync(employee.Id, date.AddDays(12));
			await MarkAsync(employee.Id, date.AddDays(12), "ABSENT");
			await MarkAsync(employee.Id, date.AddDays(13));
			await RunAsync();
			(await FindAsync(date.AddDays(9))).DeliveryStatus.ShouldBe("ACCEPTED");
			(await FindAsync(date.AddDays(12))).DeliveryStatus.ShouldBe("CANCELLED");
			(await FindAsync(date.AddDays(13))).DeliveryStatus.ShouldBe("ACCEPTED");
			mailbox.Accepted.ShouldAllBe(x => x.Recipient == employee.Email);
			mailbox.Accepted.Count.ShouldBe(4);

			var inactive = date.AddDays(8);
			await MarkAsync(employee.Id, inactive);
			await DisableAccountAsync(employee.Id);
			await RunAsync(second);
			(await FindAsync(inactive)).DeliveryStatus.ShouldBe("CANCELLED");
			mailbox.Accepted.Count.ShouldBe(4);
			var activeRule = (await reenabled.Content.ReadFromJsonAsync<AutomatedNotificationsSettingsDto>(JsonOptions))!;
			await CheckUnreachableRecipientsAsync(date, activeRule.Id, host, output);
			await CheckSchoolCursorAsync(date);
			mailbox.Accepted.Count.ShouldBe(4);
		}

		private async Task<NotificationInfoDto> FindAsync(DateOnly date)
		{
			var page = (await Client.GetFromJsonAsync<PagedResultDto<NotificationInfoDto>>(History, JsonOptions))!;
			return page.Items.Single(row => row.AttendanceDate == date);
		}

		private async Task MarkAsync(Guid employeeId, DateOnly date, string statusWire = "PRESENT")
		{
			var request = new { attendanceDate = date.ToString("yyyy-MM-dd"),
				entries = new[] { new { employeeId, statusWire } } };
			using var saved = await Client.PostAsJsonAsync("/api/hr/attendance/take-attendance/day/save", request);
			saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
		}

		private Task DisableAccountAsync(Guid employeeId) => ChangeFixtureAsync(async db =>
		{
			var employee = await db.Set<Employee>().SingleAsync(x => x.Id == employeeId);
			var user = await db.Set<IdentityUser>().SingleAsync(x => x.Id == employee.UserId);
			user.SetIsActive(false);
		});

		private Task MakeRetryDueAsync(Guid id) => ChangeFixtureAsync(async db =>
		{
			var row = await db.NotificationInfos.SingleAsync(x => x.Id == id);
			row.Attempts.ShouldBe(1);
			row.DueAt.ShouldNotBeNull();
			db.Entry(row).Property(x => x.DueAt).CurrentValue = DateTime.UtcNow.AddMinutes(-1);
		});

		private async Task ChangeFixtureAsync(Func<ShikshaMitraDbContext, Task> change)
		{
			using var scope = Factory.Services.CreateScope();
			var services = scope.ServiceProvider;
			using var tenant = services.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
			using var unit = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
			var db = await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			await change(db);
			await unit.CompleteAsync();
		}

		private async Task RunAsync(IServiceProvider? services = null)
		{
			using var scope = (services ?? Factory.Services).CreateScope();
			await AttendanceMailWorker.RunOnceAsync(scope.ServiceProvider, default);
		}
	}
}
