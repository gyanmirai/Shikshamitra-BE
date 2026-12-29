using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.HR.Payroll.Statutory;

// National rules, independent of school configuration. Publish a new row for every revision.
public sealed class SalaryTdsRule : Entity<Guid>
{
	public int TaxYear { get; private set; }
	public int Version { get; private set; }
	public DateOnly EffectiveFrom { get; private set; }
	public string ScheduleJson { get; private set; } = null!;

	private SalaryTdsRule() { }

	public SalaryTdsRule(Guid id, int taxYear, int version, DateOnly effectiveFrom, SalaryTdsSchedule schedule) : base(id)
	{
		TaxYear = taxYear;
		Version = version;
		EffectiveFrom = effectiveFrom;
		ScheduleJson = JsonSerializer.Serialize(schedule);
	}

	public SalaryTdsPolicy? Read()
	{
		try
		{
			var schedule = JsonSerializer.Deserialize<SalaryTdsSchedule>(ScheduleJson);
			if (schedule?.Valid() != true || Version < 1 || EffectiveFrom.Day != 1 ||
				SalaryTdsReview.TaxYear(EffectiveFrom.Year, EffectiveFrom.Month) != TaxYear) return null;
			return new(Id, TaxYear, Version, EffectiveFrom, schedule);
		}
		catch (JsonException) { return null; }
	}
}

public sealed record SalaryTdsPolicy(Guid Id, int TaxYear, int Version, DateOnly EffectiveFrom, SalaryTdsSchedule Schedule)
{
	public bool Covers(int year, int month) => month is >= 1 and <= 12 && year is >= 1 and <= 9999 &&
		SalaryTdsReview.TaxYear(year, month) == TaxYear && new DateOnly(year, month, 1) >= EffectiveFrom;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalaryTdsBand([property: JsonRequired] decimal From, [property: JsonRequired] decimal Rate);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalaryTdsSchedule(
	[property: JsonRequired] decimal StandardDeduction,
	[property: JsonRequired] decimal RebateThreshold,
	[property: JsonRequired] decimal CessRate,
	[property: JsonRequired] decimal MaximumAnnualSalary,
	[property: JsonRequired] SalaryTdsBand[] Bands)
{
	internal bool Valid()
	{
		if (MaximumAnnualSalary is <= 0 or > 9999999999m || StandardDeduction < 0 || StandardDeduction >= MaximumAnnualSalary ||
			RebateThreshold < 0 || RebateThreshold > MaximumAnnualSalary - StandardDeduction ||
			CessRate is < 0 or > 1 || Bands is not { Length: >= 2 and <= 64 } || Bands[0]?.From != 0) return false;
		decimal previous = -1;
		foreach (var band in Bands)
		{
			if (band == null || band.Rate is < 0 or > 1 || band.From <= previous || band.From >= MaximumAnnualSalary) return false;
			previous = band.From;
		}
		return Bands[^1].Rate > 0;
	}
}
