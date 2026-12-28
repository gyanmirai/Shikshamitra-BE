using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Communication;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Notifications;

/// <summary>Turns HR notifications on for a test school and reads what the shared queue recorded or delivered.</summary>
internal static class HrNotificationProbe
{
	internal static readonly Guid School = Guid.Parse(TestAuthHandler.TestTenantId);

	internal sealed record Captured(string EventKey, Guid SourceId, Guid? ActorId, IReadOnlyList<Guid> Recipients);

	internal sealed record Delivered(string EventKey, Guid SourceId, Guid UserId, string Title, string Body, string Link);

	/// <summary>Notices carry only secure links, which the development address is not.</summary>
	internal static void UseNotificationLinks(this IWebHostBuilder builder) => builder.ConfigureAppConfiguration(configuration =>
		configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["App:ClientUrl"] = "https://school.example.invalid" }));

	/// <summary>Disposing removes what was added, so a factory shared with other tests is left as it was.</summary>
	internal static async Task<IAsyncDisposable> UseHrNotificationsAsync(this ShikshaMitraApiTestFactory factory, Guid? school = null)
	{
		using (var scope = factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school ?? School))
		using (AsWorker(scope))
			await scope.ServiceProvider.GetRequiredService<HrNotificationDefaults>().ProvisionAsync(CancellationToken.None);
		return new Cleanup(factory, school);
	}

	internal static async Task<List<Captured>> ReadHrCapturesAsync(this ShikshaMitraApiTestFactory factory, Guid? sourceId = null,
		Guid? school = null)
	{
		var result = new List<Captured>();
		await factory.InSchoolAsync(async services =>
		{
			var rows = await (await DatabaseAsync(services)).Set<NotificationIntent>().AsNoTracking()
				.Where(x => x.EventKey.StartsWith("HR.") && (sourceId == null || x.SourceId == sourceId))
				.ToListAsync();
			result = rows.GroupBy(x => (x.CampaignId, x.EventKey, x.SourceId, x.ActorUserId)).Select(group => new Captured(
				group.Key.EventKey, group.Key.SourceId, group.Key.ActorUserId, group.SelectMany(x => JsonSerializer
					.Deserialize<NotificationRecipientRefDto[]>(x.AffectedRecipientsJson, JsonSerializerOptions.Web)!).Select(x => x.UserId!.Value).Order().ToArray())).ToList();
		}, school);
		return result;
	}

	internal static async Task DeliverHrNotificationsAsync(this ShikshaMitraApiTestFactory factory)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(School);
		using var worker = AsWorker(scope);
		await scope.ServiceProvider.GetRequiredService<NotificationTenantQueueRunner>().RunAsync(100, CancellationToken.None);
	}

	/// <summary>Why stored work did or did not reach anyone, for assertion messages.</summary>
	internal static async Task<string> DescribeHrDeliveryAsync(this ShikshaMitraApiTestFactory factory)
	{
		var text = string.Empty;
		await factory.InSchoolAsync(async services =>
		{
			var db = await DatabaseAsync(services);
			var intents = await db.Set<NotificationIntent>().AsNoTracking().Where(x => x.EventKey.StartsWith("HR."))
				.Select(x => new { x.Id, x.EventKey, x.Status, x.ErrorCode }).ToListAsync();
			var ids = intents.Select(x => x.Id).ToArray();
			var dispatches = await db.Set<NotificationDispatch>().AsNoTracking().Where(x => Enumerable.Contains(ids, x.IntentId))
				.Select(x => new { x.IntentId, x.Channel, x.Status, x.ErrorCode }).ToListAsync();
			text = string.Join(Environment.NewLine, intents.Select(x => $"{x.EventKey} {x.Status} {x.ErrorCode}: " + string.Join(", ",
				dispatches.Where(y => y.IntentId == x.Id).GroupBy(y => (y.Channel, y.Status, y.ErrorCode)).Select(y => $"{y.Key} x{y.Count()}"))));
		});
		return text;
	}

	/// <summary>Background work has no signed-in user, unlike the test host's default identity.</summary>
	internal static IDisposable AsWorker(IServiceScope scope) =>
		scope.ServiceProvider.GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity()));

	internal static async Task<List<Delivered>> ReadHrInboxAsync(this ShikshaMitraApiTestFactory factory, Guid? sourceId = null)
	{
		var result = new List<Delivered>();
		await factory.InSchoolAsync(async services =>
		{
			var db = await DatabaseAsync(services);
			result = await (from item in db.Set<NotificationInboxItem>().AsNoTracking()
				join dispatch in db.Set<NotificationDispatch>().AsNoTracking() on item.DispatchId equals dispatch.Id
				join intent in db.Set<NotificationIntent>().AsNoTracking() on dispatch.IntentId equals intent.Id
				where intent.EventKey.StartsWith("HR.") && (sourceId == null || intent.SourceId == sourceId)
				select new Delivered(intent.EventKey, intent.SourceId, item.UserId, item.Title, item.Body, item.RelativeLink)).ToListAsync();
		});
		return result;
	}

	internal static async Task InSchoolAsync(this ShikshaMitraApiTestFactory factory, Func<IServiceProvider, Task> action, Guid? school = null,
		bool complete = true)
	{
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(school ?? School);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
		await action(scope.ServiceProvider);
		if (complete) await unit.CompleteAsync();
	}

	internal static async Task<ShikshaMitraDbContext> DatabaseAsync(IServiceProvider services) =>
		await services.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();

	private sealed class Cleanup(ShikshaMitraApiTestFactory factory, Guid? school) : IAsyncDisposable
	{
		public async ValueTask DisposeAsync() => await factory.InSchoolAsync(async services =>
		{
			var db = await DatabaseAsync(services);
			// Delivered work has many protected child rows. This transaction only touches a disposable test database.
			if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlRawAsync("SET LOCAL session_replication_role = replica");
			var intents = db.Set<NotificationIntent>().Where(x => x.EventKey.StartsWith("HR."));
			var dispatches = db.Set<NotificationDispatch>().Where(x => intents.Any(intent => intent.Id == x.IntentId));
			await db.Set<NotificationInboxItem>().Where(x => dispatches.Any(dispatch => dispatch.Id == x.DispatchId)).ExecuteDeleteAsync();
			await dispatches.ExecuteDeleteAsync();
			await intents.ExecuteDeleteAsync();
			await db.Set<CommunicationCampaign>().Where(x => x.CampaignType == NotificationCampaignTypes.HR).ExecuteDeleteAsync();
			await db.Set<NotificationRule>().Where(x => x.EventKey.StartsWith("HR.")).ExecuteDeleteAsync();
			var revisions = db.Set<CommunicationTemplateRevision>().Where(x => x.EventKey.StartsWith("HR."));
			var templates = await revisions.Select(x => x.TemplateId).Distinct().ToArrayAsync();
			await db.Set<CommunicationTemplate>().Where(x => Enumerable.Contains(templates, x.Id))
				.ExecuteUpdateAsync(setters => setters.SetProperty(x => x.CurrentNotificationRevisionId, (Guid?)null));
			await revisions.ExecuteDeleteAsync();
			await db.Set<CommunicationTemplate>().Where(x => Enumerable.Contains(templates, x.Id)).ExecuteDeleteAsync();
		}, school);
	}
}
