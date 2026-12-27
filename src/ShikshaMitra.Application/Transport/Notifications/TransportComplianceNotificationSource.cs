using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShikshaMitra.Communication.Notifications;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;
using static ShikshaMitra.Communication.Notifications.TransportNotificationEventKeys;

namespace ShikshaMitra.Transport.Notifications;

[RemoteService(false), ExposeServices(typeof(INotificationDueSource), typeof(TransportComplianceNotificationSource))]
public sealed class TransportComplianceNotificationSource(ICurrentTenant tenant, NotificationSchoolTimeZone schoolZone,
	IRepository<TransportVehicleCompliance, Guid> compliance, IRepository<TransportVehicle, Guid> vehicles,
	IRepository<AcademicYear, Guid> years,
	IRepository<EducationMedium, Guid> mediums, IRepository<EducationBoard, Guid> boards,
	IRepository<NotificationRule, Guid> rules, TransportOfficeRecipients office, TransportNotificationEvidence evidence,
	IAsyncQueryableExecuter queries) : INotificationDueSource, INotificationSourceDefinition, ITransientDependency
{
	private const int DaysBeforeExpiry = 30;
	private const int DaysAfterExpiry = 30;
	public string SourceType => ComplianceSource;
	public static IReadOnlyCollection<string> SupportedEvents { get; } =
		Array.AsReadOnly(new[] { ComplianceExpiring, ComplianceExpired });
	public IReadOnlyCollection<string> EventKeys => SupportedEvents;
	public IReadOnlyCollection<string> ScheduledEventKeys => EventKeys;

	public async Task<NotificationDueSourcePage> ReadPageAsync(NotificationDueScanRequest request, CancellationToken token)
	{
		if (tenant.Id != request.TenantId || request.PageSize is < 1 or > 100) return new([], null);
		var enabled = (await rules.GetQueryableAsync()).Where(x => x.TenantId == request.TenantId && !x.IsDeleted &&
			x.IsEnabled && (x.EventKey == ComplianceExpiring || x.EventKey == ComplianceExpired));
		if (!await queries.AnyAsync(enabled, token)) return new([], null);
		var zone = await schoolZone.GetAsync(token);
		var today = SchoolDate(request.Now, zone);
		var first = today.AddDays(-DaysAfterExpiry);
		var last = today.AddDays(DaysBeforeExpiry);
		var source = (await QueryAsync(request.TenantId)).Where(x => x.Expiry >= first && x.Expiry <= last &&
			enabled.Any(rule => rule.EventKey == (x.Expiry < today ? ComplianceExpired : ComplianceExpiring) &&
				(!rule.AcademicYearId.HasValue || rule.AcademicYearId == x.YearId) &&
				(!rule.BoardId.HasValue || rule.BoardId == x.BoardId) && (!rule.MediumId.HasValue || rule.MediumId == x.MediumId)));
		if (request.Continuation is { } cursor)
		{
			var parts = cursor.Split(':');
			if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out var previous) || !int.TryParse(parts[1], out var kind))
				throw new BusinessException(NotificationErrorCodes.StateConflict);
			source = source.Where(x => x.Id.CompareTo(previous) > 0 || x.Id == previous && x.Kind > kind);
		}
		var page = await queries.ToListAsync(source.OrderBy(x => x.Id).ThenBy(x => x.Kind).Take(request.PageSize + 1), token);
		var candidates = new List<NotificationDueSourceCandidate>();
		foreach (var row in page.Take(request.PageSize))
		{
			var key = row.Expiry.Date < today ? ComplianceExpired : ComplianceExpiring;
			var (start, end) = Window(key, row.Expiry, zone);
			if (request.Now >= start && request.Now < end)
				candidates.Add(new(key, row.Id, Revision(row), row.Scope, start, end, NotificationDueTimeMode.FixedOccurrence));
		}
		var next = page.Count > request.PageSize ? page[request.PageSize - 1] : null;
		return new(candidates, next == null ? null : $"{next.Id:N}:{next.Kind}");
	}

	public async Task<NotificationSourceSnapshot> LoadAsync(NotificationIntentContext context, CancellationToken token)
	{
		if (tenant.Id != context.TenantId || context.SourceType != ComplianceSource || !EventKeys.Contains(context.EventKey) ||
			context.DueOccurrenceAt == null) return TransportNotificationEvidence.Unavailable(context);
		var parts = context.SourceRevision.Split(':');
		if (parts.Length != 2 || !int.TryParse(parts[0], out var kind)) return TransportNotificationEvidence.Unavailable(context);
		var row = await queries.SingleOrDefaultAsync((await QueryAsync(context.TenantId)).Where(x => x.Id == context.SourceId && x.Kind == kind), token);
		if (row == null || Revision(row) != context.SourceRevision || row.Scope != context.SourceScope)
			return TransportNotificationEvidence.Unavailable(context);
		var zone = await schoolZone.GetAsync(token);
		var (start, end) = Window(context.EventKey, row.Expiry, zone);
		var now = context.CheckedAt ?? context.OccurredAt;
		if (start != context.DueOccurrenceAt || now < start || now >= end)
			return TransportNotificationEvidence.Unavailable(context);
		var recipients = await office.ReadAsync(context.TenantId, row.Scope, context.AffectedRecipients, token);
		return await evidence.SnapshotAsync(context, row.Scope, recipients, end, new()
		{
			["certificate_type"] = new(NotificationVariableType.Text, row.Kind switch { 1 => "insurance", 2 => "PUC", _ => "fitness" }),
			["vehicle_number"] = new(NotificationVariableType.Text, row.VehicleNumber),
			["expiry_date"] = new(NotificationVariableType.Date, row.Expiry.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
		});
	}

	private async Task<IQueryable<ComplianceDate>> QueryAsync(Guid tenantId)
	{
		var eligible = from item in await compliance.GetQueryableAsync()
			join vehicle in await vehicles.GetQueryableAsync() on item.VehicleId equals vehicle.Id
			where item.TenantId == tenantId && !item.IsDeleted && vehicle.TenantId == tenantId && !vehicle.IsDeleted &&
				vehicle.Status != TransportVehicleStatus.Inactive &&
				(item.AcademicYearId.HasValue ? vehicle.AcademicYearId == item.AcademicYearId :
				 !vehicle.AcademicYearId.HasValue && vehicle.AcademicMediumId == item.AcademicMediumId)
			select new { item.Id, item.InsuranceExpiryDate, item.PucExpiryDate, item.FitnessExpiryDate,
				item.AcademicYearId, item.AcademicMediumId, VehicleNumber = vehicle.RegistrationNo };
		var yearRecords = from item in eligible
			join year in await years.GetQueryableAsync() on item.AcademicYearId equals (Guid?)year.Id
			where year.TenantId == tenantId && !year.IsDeleted
			select new { item.Id, item.InsuranceExpiryDate, item.PucExpiryDate, item.FitnessExpiryDate,
				YearId = year.Id, BoardId = (Guid?)null, MediumId = (Guid?)null, item.VehicleNumber };
		var legacyRecords = from item in eligible
			join medium in await mediums.GetQueryableAsync() on item.AcademicMediumId equals medium.Id
			join board in await boards.GetQueryableAsync() on medium.EducationBoardId equals board.Id
			where !item.AcademicYearId.HasValue && medium.TenantId == tenantId && !medium.IsDeleted &&
				board.TenantId == tenantId && !board.IsDeleted
			select new { item.Id, item.InsuranceExpiryDate, item.PucExpiryDate, item.FitnessExpiryDate,
				YearId = board.AcademicYearId, BoardId = (Guid?)board.Id, MediumId = (Guid?)medium.Id, item.VehicleNumber };
		var records = yearRecords.Concat(legacyRecords);
		return records.Where(x => x.InsuranceExpiryDate.HasValue)
			.Select(x => new ComplianceDate { Id = x.Id, Kind = 1, Expiry = x.InsuranceExpiryDate!.Value, YearId = x.YearId, BoardId = x.BoardId, MediumId = x.MediumId, VehicleNumber = x.VehicleNumber })
			.Concat(records.Where(x => x.PucExpiryDate.HasValue)
				.Select(x => new ComplianceDate { Id = x.Id, Kind = 2, Expiry = x.PucExpiryDate!.Value, YearId = x.YearId, BoardId = x.BoardId, MediumId = x.MediumId, VehicleNumber = x.VehicleNumber }))
			.Concat(records.Where(x => x.FitnessExpiryDate.HasValue)
				.Select(x => new ComplianceDate { Id = x.Id, Kind = 3, Expiry = x.FitnessExpiryDate!.Value, YearId = x.YearId, BoardId = x.BoardId, MediumId = x.MediumId, VehicleNumber = x.VehicleNumber }));
	}

	private static DateTime SchoolDate(DateTimeOffset instant, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(instant, zone).Date;
	private static string Revision(ComplianceDate row) => $"{row.Kind}:{row.Expiry.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}";
	private static (DateTimeOffset Start, DateTimeOffset End) Window(string key, DateTime expiry, TimeZoneInfo zone)
	{
		var start = key == ComplianceExpiring ? expiry.Date.AddDays(-DaysBeforeExpiry) : expiry.Date.AddDays(1);
		var end = key == ComplianceExpiring ? expiry.Date.AddDays(1) : expiry.Date.AddDays(DaysAfterExpiry + 1);
		return (new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(start, DateTimeKind.Unspecified), zone)),
			new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(end, DateTimeKind.Unspecified), zone)));
	}

	private sealed class ComplianceDate
	{
		public Guid Id { get; init; }
		public int Kind { get; init; }
		public DateTime Expiry { get; init; }
		public Guid YearId { get; init; }
		public Guid? BoardId { get; init; }
		public Guid? MediumId { get; init; }
		public string VehicleNumber { get; init; } = string.Empty;
		internal NotificationSourceScopeDto Scope => new(YearId, BoardId, MediumId);
	}
}
