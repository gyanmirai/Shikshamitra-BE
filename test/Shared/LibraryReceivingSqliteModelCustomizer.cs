using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ShikshaMitra.Communication;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.FeeRefund;
using ShikshaMitra.HR.Calendar.Events;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Receiving;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentEnrollments.Admissions;

namespace ShikshaMitra.Testing;

// SQLite cannot order DateTimeOffset. Preserve every UTC tick in this test-only
// mapping; production PostgreSQL keeps its native timestamptz model and guards.
internal sealed class LibraryReceivingSqliteModelCustomizer(ModelCustomizerDependencies dependencies)
	: RelationalModelCustomizer(dependencies)
{
	public override void Customize(ModelBuilder modelBuilder, DbContext context)
	{
		base.Customize(modelBuilder, context);
		if (context.Database.ProviderName != "Microsoft.EntityFrameworkCore.Sqlite") return;
		if (modelBuilder.Model.FindEntityType(typeof(FamilySuggestion)) != null)
			modelBuilder.Entity<FamilySuggestion>().Property(suggestion => suggestion.CreatedAt)
				.HasConversion(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
				.HasColumnType("INTEGER");
		if (modelBuilder.Model.FindEntityType(typeof(FamilyAppointment)) != null)
		{
			var appointments = modelBuilder.Entity<FamilyAppointment>();
			appointments.Property(appointment => appointment.CreatedAt)
				.HasConversion(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
				.HasColumnType("INTEGER");
			appointments.Property(appointment => appointment.StartAt)
				.HasConversion(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
				.HasColumnType("INTEGER");
		}
		modelBuilder.Entity<LibraryStockReceipt>().Property(receipt => receipt.RecordedAt)
			.HasConversion(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
			.HasColumnType("INTEGER");
		if (modelBuilder.Model.FindEntityType(typeof(Event)) != null)
		{
			var events = modelBuilder.Entity<Event>();
			foreach (var date in new[] { events.Property(e => e.MeetingDate), events.Property(e => e.StartDate), events.Property(e => e.EndDate) })
				date.HasConversion(value => value!.Value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
					.HasColumnType("INTEGER");
		}
		if (modelBuilder.Model.FindEntityType(typeof(ChargeRequest)) != null)
			modelBuilder.Entity<ChargeRequest>().Property(request => request.DueDate)
				.HasConversion(value => value!.Value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
				.HasColumnType("INTEGER");
		if (modelBuilder.Model.FindEntityType(typeof(CommunicationCampaign)) != null)
		{
			var campaigns = modelBuilder.Entity<CommunicationCampaign>();
			campaigns.Property(campaign => campaign.DueAt)
				.HasConversion(value => value!.Value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
				.HasColumnType("INTEGER");
			campaigns.Property(campaign => campaign.PublishedAt)
				.HasConversion(value => value!.Value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
				.HasColumnType("INTEGER");
			campaigns.Property(campaign => campaign.ScheduledAt)
				.HasConversion(value => value!.Value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
				.HasColumnType("INTEGER");
		}
		if (modelBuilder.Model.FindEntityType(typeof(SchoolSchedule)) != null)
			modelBuilder.Entity<SchoolSchedule>().Property(schedule => schedule.CreatedAt)
				.HasConversion(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
				.HasColumnType("INTEGER");
		if (modelBuilder.Model.FindEntityType(typeof(StudentRecordReportJob)) != null)
			modelBuilder.Entity<StudentRecordReportJob>().Property(job => job.ExpiresAt)
				.HasConversion(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
				.HasColumnType("INTEGER");
		// SQLite needs sortable UTC ticks for the due-reminder timestamp comparison.
		if (modelBuilder.Model.FindEntityType(typeof(AdmissionInquiryFollowUp)) != null)
			modelBuilder.Entity<AdmissionInquiryFollowUp>().Property(followUp => followUp.ScheduledAt)
				.HasConversion(value => (value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value).Ticks,
					ticks => new DateTime(ticks, DateTimeKind.Utc))
				.HasColumnType("INTEGER");
		if (modelBuilder.Model.FindEntityType(typeof(Charge)) != null)
			modelBuilder.Entity<Charge>().Property(charge => charge.AppliedOn)
				.HasConversion(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
				.HasColumnType("INTEGER");
		if (modelBuilder.Model.FindEntityType(typeof(FeeRefundAccountingEntry)) != null)
			modelBuilder.Entity<FeeRefundAccountingEntry>().Property(entry => entry.PostedAt)
				.HasConversion(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
				.HasColumnType("INTEGER");
		// SQLite NUMERIC affinity otherwise coerces the decimal(18,2) boundary
		// to 10000000000000000. Native PostgreSQL tests verify actual precision.
		if (modelBuilder.Model.FindEntityType(typeof(Book)) != null)
			modelBuilder.Entity<Book>().Property(book => book.Price)
				.HasConversion<string>().HasColumnType("TEXT");
		// The professional-tax reader orders by a decimal(18,2) salary floor.
		// Store its exact minor units so the SQLite provider can execute the same ordered query.
		if (modelBuilder.Model.FindEntityType(typeof(ProfessionalTax)) != null)
			modelBuilder.Entity<ProfessionalTax>().Property(range => range.FromSalary)
				.HasConversion(value => decimal.ToInt64(value * 100m), cents => cents / 100m)
				.HasColumnType("INTEGER");
		// PostgreSQL's array default is only needed for its additive register migration.
		if (modelBuilder.Model.FindEntityType(typeof(PayrollPreviewEmployee)) != null)
			modelBuilder.Entity<PayrollPreviewEmployee>().Property(row => row.RegisterIssueCodes).HasDefaultValueSql(null);
		if (modelBuilder.Model.FindEntityType(typeof(PayrollRunItemSnapshot)) != null)
			modelBuilder.Entity<PayrollRunItemSnapshot>().Property(row => row.RegisterIssueCodes).HasDefaultValueSql(null);
	}
}
