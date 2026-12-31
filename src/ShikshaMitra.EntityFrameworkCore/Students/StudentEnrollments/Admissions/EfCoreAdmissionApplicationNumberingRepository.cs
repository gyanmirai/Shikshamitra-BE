using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp;

namespace ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;

public class EfCoreAdmissionApplicationNumberingRepository(IDbContextProvider<ShikshaMitraDbContext> provider, ICurrentTenant tenant)
	: IAdmissionApplicationNumberingRepository, ITransientDependency
{
	private Guid StoredTenantId => tenant.Id ?? Guid.Empty;
	public async Task LockAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application)
	{
		var db = await provider.GetDbContextAsync();
		if (!db.Database.IsNpgsql()) return; // SQLite integration tests; production is PostgreSQL.
		if (db.Database.CurrentTransaction == null) throw new InvalidOperationException("Number allocation requires a transaction.");
		var scope = kind == AdmissionReferenceKind.Inquiry ? ":inquiry" : "";
		var key = BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes($"admission-numbering:{StoredTenantId}{scope}")), 0);
		await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})");
	}
	public async Task LockInquiryModeAsync(bool shared)
	{
		var db = await provider.GetDbContextAsync();
		if (!db.Database.IsNpgsql()) return;
		if (db.Database.CurrentTransaction == null) throw new InvalidOperationException("Number allocation requires a transaction.");
		var key = BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes($"admission-numbering:{StoredTenantId}:inquiry-mode")), 0);
		if (shared) await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared({key})");
		else await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})");
	}
	public async Task<AdmissionApplicationNumberingRule?> GetCurrentAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application) =>
		await (await provider.GetDbContextAsync()).Set<AdmissionApplicationNumberingRule>().AsNoTracking()
			.Where(x => x.StoredTenantId == StoredTenantId && x.Kind == kind).OrderByDescending(x => x.Version).FirstOrDefaultAsync();
	public async Task<AdmissionApplicationNumberingRule?> GetScopeRuleAsync(AdmissionReferenceKind kind, EducationBoardType? boardType) =>
		await (await provider.GetDbContextAsync()).Set<AdmissionApplicationNumberingRule>().AsNoTracking()
			.Where(x => x.StoredTenantId == StoredTenantId && x.Kind == kind && x.BoardType == boardType)
			.OrderByDescending(x => x.Version).FirstOrDefaultAsync();
	public async Task<List<AdmissionApplicationNumberingRule>> GetHistoryAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application) =>
		await (await provider.GetDbContextAsync()).Set<AdmissionApplicationNumberingRule>().AsNoTracking()
			.Where(x => x.StoredTenantId == StoredTenantId && x.Kind == kind).OrderByDescending(x => x.Version).ToListAsync();
	public async Task<bool> HasIssuedAsync(AdmissionReferenceKind kind = AdmissionReferenceKind.Application, EducationBoardType? boardType = null)
	{
		var query = (await provider.GetDbContextAsync()).Set<AdmissionApplicationNumberCounter>().Where(x => x.StoredTenantId == StoredTenantId);
		var prefix = AdmissionApplicationNumberingRule.CounterNamespace(kind, boardType);
		if (boardType.HasValue) return await query.AnyAsync(x => x.ScopeKey.StartsWith(prefix));
		return kind == AdmissionReferenceKind.Inquiry
			? await query.AnyAsync(x => x.ScopeKey.StartsWith(prefix) && !x.ScopeKey.StartsWith("i:b"))
			: await query.AnyAsync(x => !x.ScopeKey.StartsWith("i:") && !x.ScopeKey.StartsWith("b"));
	}
	public async Task InsertRuleAsync(AdmissionApplicationNumberingRule rule)
	{
		var db = await provider.GetDbContextAsync();
		await db.Set<AdmissionApplicationNumberingRule>().AddAsync(rule);
		await db.SaveChangesAsync();
	}
	public async Task<bool> NumberExistsAsync(string number, AdmissionReferenceKind kind = AdmissionReferenceKind.Application) =>
		await IssuedNumbers(await provider.GetDbContextAsync(), kind).AnyAsync(value => value == number);

	private IQueryable<string> IssuedNumbers(ShikshaMitraDbContext db, AdmissionReferenceKind kind) => kind == AdmissionReferenceKind.Inquiry
		? db.Set<AdmissionInquiry>().IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == tenant.Id).Select(x => x.InquiryNumber)
		: db.Set<AdmissionApplication>().IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == tenant.Id).Select(x => x.ApplicationNumber);
	public async Task<long> TakeNextAsync(AdmissionApplicationNumberingRule rule, string scopeKey, string yearText)
	{
		var db = await provider.GetDbContextAsync();
		var next = await PeekNextAsync(rule, scopeKey, yearText);
		var counter = await db.Set<AdmissionApplicationNumberCounter>().SingleOrDefaultAsync(x => x.StoredTenantId == StoredTenantId && x.ScopeKey == scopeKey);
		if (counter == null)
		{
			counter = new(Guid.NewGuid(), tenant.Id, scopeKey, rule.StartingNumber);
			await db.Set<AdmissionApplicationNumberCounter>().AddAsync(counter);
		}
		counter.EnsureFloor(next, rule.Version, yearText);
		var value = counter.TakeNext();
		await db.SaveChangesAsync();
		return value;
	}
	// Both preview and allocation use this read-only calculation; preview never creates a counter.
	public async Task<long> PeekNextAsync(AdmissionApplicationNumberingRule rule, string scopeKey, string yearText)
	{
		var db = await provider.GetDbContextAsync();
		var counter = await db.Set<AdmissionApplicationNumberCounter>().AsNoTracking()
			.SingleOrDefaultAsync(x => x.StoredTenantId == StoredTenantId && x.ScopeKey == scopeKey);
		var next = Math.Max(rule.StartingNumber, counter?.NextValue ?? 1);
		if (rule.GetSeriesVersion().HasValue)
			return await FindNextAvailableAsync(db, rule, yearText, next);
		// Once adopted, registrations only advance this counter; do not rescan history on every allocation.
		if (counter?.LastRuleVersion == rule.Version && counter.LastYearText == yearText) return next;
		var legacy = db.Set<AdmissionReferenceSequence>().AsNoTracking()
			.Where(x => x.StoredTenantId == StoredTenantId && x.Kind == rule.Kind);
		var periodKey = scopeKey[AdmissionApplicationNumberingRule.CounterNamespace(rule.Kind, rule.BoardType).Length..];
		if (rule.ResetPolicy == AdmissionNumberResetPolicy.AcademicYear)
		{
			var yearId = Guid.ParseExact(periodKey["academic:".Length..], "N");
			var cycles = db.Set<AdmissionCycle>().IgnoreQueryFilters().AsNoTracking().Where(cycle => cycle.TenantId == tenant.Id && cycle.AcademicYearId == yearId);
			var numbers = rule.Kind == AdmissionReferenceKind.Inquiry
				? await (from inquiry in db.Set<AdmissionInquiry>().IgnoreQueryFilters().AsNoTracking()
					join cycle in cycles on inquiry.AdmissionCycleId equals cycle.Id
					where inquiry.TenantId == tenant.Id && inquiry.InquiryNumber.StartsWith("INQ-") select inquiry.InquiryNumber).ToListAsync()
				: await (from application in db.Set<AdmissionApplication>().IgnoreQueryFilters().AsNoTracking()
					join cycle in cycles on application.AdmissionCycleId equals cycle.Id
					where application.TenantId == tenant.Id && application.ApplicationNumber.StartsWith("APP-") select application.ApplicationNumber).ToListAsync();
			var highest = numbers.Select(number => ReadLegacySequence(number, rule.Kind)).DefaultIfEmpty().Max();
			next = Math.Max(next, checked(highest + 1));
		}
		else
		{
			if (rule.ResetPolicy == AdmissionNumberResetPolicy.CalendarYear)
			{
				var year = int.Parse(periodKey["calendar:".Length..], System.Globalization.CultureInfo.InvariantCulture);
				legacy = legacy.Where(x => x.Year == year);
			}
			next = Math.Max(next, await legacy.Select(x => (long?)x.NextValue).MaxAsync() ?? 1);
		}
		if (counter?.LastRuleVersion != rule.Version || counter.LastYearText != yearText)
		{
			var prefix = rule.NumberPrefix(yearText);
			var candidates = await IssuedNumbers(db, rule.Kind).Where(number => number.StartsWith(prefix)).ToListAsync();
			var highest = candidates.Select(x => rule.TryReadSequence(x, yearText, out var n) ? n : 0).DefaultIfEmpty().Max();
			next = Math.Max(next, checked(highest + 1));
		}
		return next;
	}
	private async Task<long> FindNextAvailableAsync(ShikshaMitraDbContext db,
		AdmissionApplicationNumberingRule rule, string yearText, long next)
	{
		// Check bounded batches to find the first unused exact number without loading
		// the entire school's application history into memory.
		while (true)
		{
			const int batchSize = 100;
			var candidates = new List<string>(batchSize);
			for (var offset = 0; offset < batchSize; offset++)
			{
				try
				{
					candidates.Add(rule.Format(checked(next + offset), yearText));
				}
				catch (Exception exception) when (exception is BusinessException or OverflowException)
				{
					if (candidates.Count == 0) throw;
					break;
				}
			}
			var candidateArray = candidates.ToArray();
			var existing = await IssuedNumbers(db, rule.Kind).Where(number => Enumerable.Contains(candidateArray, number)).ToListAsync();
			var used = existing.ToHashSet(StringComparer.Ordinal);
			for (var index = 0; index < candidates.Count; index++)
			{
				if (!used.Contains(candidates[index])) return checked(next + index);
			}
			next = checked(next + candidates.Count);
		}
	}
	private static long ReadLegacySequence(string number, AdmissionReferenceKind kind)
	{
		var parts = number.Split('-');
		return parts.Length == 3 && parts[0] == (kind == AdmissionReferenceKind.Inquiry ? "INQ" : "APP") && parts[1].Length == 4 && parts[1].All(char.IsAsciiDigit) &&
			parts[2].All(char.IsAsciiDigit) && long.TryParse(parts[2], out var value) ? value : 0;
	}
}
