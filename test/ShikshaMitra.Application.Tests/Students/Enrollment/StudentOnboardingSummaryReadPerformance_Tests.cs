using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.AcademicSetups;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Onboarding_credentials_queue_batches_parent_flow_metadata_without_changing_filtered_totals() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateOnboardingWorklistFixtureAsync();
			await WithUnitOfWorkAsync(async () =>
			{
				var requests = GetRequiredService<IRepository<StudentCredentialEmailRequest, Guid>>();
				foreach (var item in fixture.Cases)
				{
					var request = NewNormalCredentialRequest(item);
					request.RequireSavedOwnerValidation(TestUserId);
					await requests.InsertAsync(request, true);
				}
			});
			async Task<int> Measure(StudentOnboardingStatus? status, int skipCount, int expectedTotal) => await WithUnitOfWorkAsync(async () =>
			{
				var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				db.ChangeTracker.Clear();
				using var capture = new AcademicQueryCounter(db.Database.GetDbConnection());
				var result = await GetRequiredService<IStudentOnboardingAppService>().GetListAsync(new()
				{
					StandardId = fixture.Offering.StandardId, PendingTask = "credentials", Status = status, SkipCount = skipCount, MaxResultCount = 1
				});
				result.TotalCount.ShouldBe(expectedTotal, "Each matching case has a pending staff-requested credential email.");
				result.Items.Count.ShouldBe(skipCount < expectedTotal ? 1 : 0);
				result.Items.ShouldAllBe(item => item.CredentialsPending);
				return capture.ReadCommands.Count(sql => sql.Contains("FROM \"AppAdmissionApplicants\"", StringComparison.Ordinal));
			});
			// Empty pages isolate the filtering batch from the fresh metadata read during row mapping.
			var single = await Measure(StudentOnboardingStatus.Pending, skipCount: 1, expectedTotal: 1);
			var all = await Measure(null, skipCount: 4, expectedTotal: 4);
			var populated = await Measure(null, skipCount: 0, expectedTotal: 4);
			Console.WriteLine($"SQLite credentials queue applicant reads for one candidate, four candidates, and one returned row: {single}/{all}/{populated}.");
			single.ShouldBe(0, "A normal staff-requested credential email does not need a sibling parent-flow read.");
			all.ShouldBe(0, "Normal credential requests should avoid unnecessary sibling parent-flow reads regardless of cohort size.");
			populated.ShouldBeLessThanOrEqualTo(1, "Mapping the returned row should not introduce repeated parent-flow reads.");
		});

	[Fact]
	public Task Onboarding_analytics_aggregates_scoped_counts_in_one_case_read() =>
		RunCertificationScenarioAsync(async () =>
		{
			await CreateOnboardingWorklistFixtureAsync();
			await WithUnitOfWorkAsync(async () =>
			{
				var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				db.ChangeTracker.Clear();
				using var capture = new AcademicQueryCounter(db.Database.GetDbConnection());
				var result = await GetRequiredService<IStudentOnboardingAppService>().GetAnalyticsAsync();
				result.ActiveCases.ShouldBe(4);
				result.Pending.ShouldBe(1);
				result.InProgress.ShouldBe(3);
				result.ReadyForActivation.ShouldBe(0);
				result.NeedsAttention.ShouldBe(0);
				result.Overdue.ShouldBe(0);
				result.Completed.ShouldBe(0);
				result.Cancelled.ShouldBe(0);
				var caseReads = capture.ReadCommands.Count(sql => sql.Contains("FROM \"AppStudentOnboardingCases\"", StringComparison.Ordinal));
				Console.WriteLine($"SQLite onboarding analytics: {capture.ReadCount} reads, {caseReads} case reads.");
				caseReads.ShouldBe(1, "Dashboard counts should share one scoped aggregate query.");
			});
			using (_currentTenant.Change(Guid.NewGuid()))
			{
				var empty = await GetRequiredService<IStudentOnboardingAppService>().GetAnalyticsAsync();
				empty.ActiveCases.ShouldBe(0);
				empty.Pending.ShouldBe(0);
				empty.InProgress.ShouldBe(0);
				empty.Overdue.ShouldBe(0);
			}
		});

	[Fact]
	public Task Onboarding_placement_choices_batch_active_enrollment_counts_and_ignore_legacy_holds() =>
		RunCertificationScenarioAsync(async () =>
		{
			var fixture = await CreateOnboardingWorklistFixtureAsync();
			var first = await MeasurePlacementChoicesAsync(fixture.Cases[0].Id);
			var optionA = first.Items.Single(item => item.Id == fixture.DivisionA);
			optionA.Name.ShouldBe("Worklist A");
			optionA.Capacity.ShouldBe(30);
			optionA.LiveReservations.ShouldBe(0);
			optionA.AvailableSeats.ShouldBe(30 - optionA.ActiveEnrollments);
			first.Items.Single(item => item.Id == fixture.DivisionB).LiveReservations.ShouldBe(0);
			await WithUnitOfWorkAsync(async () =>
			{
				var manager = GetRequiredService<DivisionManager>();
				var divisions = GetRequiredService<IRepository<Division, Guid>>();
				for (var index = 0; index < 4; index++)
					await divisions.InsertAsync(await manager.CreateAsync(fixture.Offering.StandardId, $"Perf extra {index}", 30), true);
				await GetRequiredService<IRepository<StudentSeatReservation, Guid>>().InsertAsync(new(
					Guid.NewGuid(), TestTenantId, fixture.Cases[3].Id, fixture.Cases[0].AcademicYearId,
					fixture.Offering.StandardId, fixture.DivisionA, 3, DateTime.UtcNow.AddHours(-2), DateTime.UtcNow.AddHours(-1)), true);
			});
			var many = await MeasurePlacementChoicesAsync(fixture.Cases[0].Id);
			many.Items.Count.ShouldBe(first.Items.Count + 4);
			many.Items.Single(item => item.Id == fixture.DivisionA).AvailableSeats.ShouldBe(optionA.AvailableSeats);
			Console.WriteLine($"SQLite onboarding placements: {first.Items.Count} divisions={first.Reads} reads; {many.Items.Count} divisions={many.Reads} reads.");
			many.Reads.ShouldBeLessThanOrEqualTo(first.Reads, "Choice query count must stay fixed as divisions grow.");
			many.TrackedDivisions.ShouldBe(0);
			many.TrackedReservations.ShouldBe(0);
		});

	private async Task<(System.Collections.Generic.IReadOnlyList<StudentOnboardingPlacementOptionDto> Items, int Reads, int TrackedDivisions, int TrackedReservations)> MeasurePlacementChoicesAsync(Guid caseId) =>
		await WithUnitOfWorkAsync(async () =>
		{
			var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			db.ChangeTracker.Clear();
			using var capture = new AcademicQueryCounter(db.Database.GetDbConnection());
			var result = await GetRequiredService<IStudentOnboardingAppService>().GetPlacementOptionsAsync(caseId);
			return (result, capture.ReadCount, db.ChangeTracker.Entries<Division>().Count(), db.ChangeTracker.Entries<StudentSeatReservation>().Count());
		});
}
