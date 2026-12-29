using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ShikshaMitra.HR.Payroll.Statutory;

public class SalaryTdsRuleConfiguration : IEntityTypeConfiguration<SalaryTdsRule>
{
	public void Configure(EntityTypeBuilder<SalaryTdsRule> builder)
	{
		builder.ToTable("HR_SalaryTdsRules");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.ScheduleJson).HasColumnType("jsonb").IsRequired();
		builder.HasIndex(x => new { x.TaxYear, x.Version }).IsUnique();
		builder.HasData(new SalaryTdsRule(Guid.Parse("b78d3634-1073-48e8-ab9f-a417ae5f0101"), 2026, 1, new DateOnly(2026, 4, 1),
			new SalaryTdsSchedule(75000m, 1200000m, .04m, 5075000m,
				[new(0, 0), new(400000, .05m), new(800000, .10m), new(1200000, .15m),
				 new(1600000, .20m), new(2000000, .25m), new(2400000, .30m)])));
	}
}
