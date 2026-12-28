using System;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp;
using Xunit;

namespace ShikshaMitra.Students.Enrollment;

public class AdmissionReportCriteria_Tests
{
	[Fact]
	public void Local_day_covers_only_the_selected_school_date()
	{
		var input = new AdmissionReportInput { From = new DateOnly(2026, 12, 7), To = new DateOnly(2026, 12, 7) };

		var (start, end) = AdmissionReportCriteria.LocalWindow(input);

		Assert.Equal(new DateTime(2026, 12, 6, 18, 30, 0, DateTimeKind.Utc), start);
		Assert.Equal(new DateTime(2026, 12, 7, 18, 30, 0, DateTimeKind.Utc), end);
		Assert.Equal(input.From, AdmissionReportCriteria.LocalDate(start!.Value));
		Assert.Equal(input.To, AdmissionReportCriteria.LocalDate(end!.Value.AddTicks(-1)));
	}

	[Fact]
	public void Reversed_window_and_unknown_report_values_are_rejected()
	{
		var input = new AdmissionReportInput
		{
			ReportType = "Applications", AcademicYearId = Guid.NewGuid(),
			From = new DateOnly(2026, 12, 8), To = new DateOnly(2026, 12, 7)
		};

		Assert.Throws<BusinessException>(() => AdmissionReportCriteria.Normalize(input));
		input.To = input.From;
		input.PendingWith = "unexpected";
		Assert.Throws<BusinessException>(() => AdmissionReportCriteria.Normalize(input));
	}

	[Fact]
	public void Overview_uses_month_grouping_by_default()
	{
		var input = new AdmissionReportInput { ReportType = "Overview", AcademicYearId = Guid.NewGuid() };

		AdmissionReportCriteria.Normalize(input);

		Assert.Equal("month", input.GroupBy);
	}

	[Fact]
	public void New_overview_defaults_to_week_and_validates_scope_arrays()
	{
		var id = Guid.NewGuid();
		var input = new AdmissionReportInput { ReportType = "Overview", AcademicYearId = id, OverviewFilters = new() { CycleIds = [id, id] } };
		AdmissionReportCriteria.Normalize(input);
		Assert.Equal("week", input.GroupBy);
		Assert.Equal(new[] { id }, input.OverviewFilters.CycleIds);
		input.OverviewFilters.OfferingIds = [Guid.Empty];
		Assert.Throws<BusinessException>(() => AdmissionReportCriteria.Normalize(input));
	}
}
