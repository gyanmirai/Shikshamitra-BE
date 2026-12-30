using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Fees.Collections.Dtos;
using ShikshaMitra.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.FeeCollection;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Collections;

public partial class LateFeeCollectionRuntime_Tests
{
	[Fact]
	public async Task Summary_default_page_only_reads_dues_for_visible_payers()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var (year, originalStudentId, _, originalDueId, _) = await SeedStudentWithOverdueDueFeeAsync(10, true);
			var originalStudent = await _studentRepo.GetAsync(originalStudentId);
			var assignment = (await _studentFeeStructureRepo.GetListAsync(x => x.StudentId == originalStudentId)).Single();
			var due = await _dueFeeRepo.GetAsync(originalDueId);
			var stage = (await _stageRepo.GetListAsync(x => x.EducationMediumId == originalStudent.AcademicMediumId)).Single();
			for (var index = 1; index < 3; index++)
				await AddPolicyReadStudentAsync(originalStudent, assignment, due, stage.Id, index);
			var input = new GetFeeCollectionSummaryInput
			{
				AcademicYearId = year, BoardId = originalStudent.AcademicBoardId!.Value,
				EducationMediumId = originalStudent.AcademicMediumId, MaxResultCount = 1
			};
			var complete = await _feeCollections.GetSummaryAsync(new GetFeeCollectionSummaryInput
			{
				AcademicYearId = year, BoardId = originalStudent.AcademicBoardId.Value,
				EducationMediumId = originalStudent.AcademicMediumId, MaxResultCount = 100
			});
			complete.TotalCount.ShouldBe(3);
			var offPageStudentId = complete.Items[1].StudentId!.Value;
			await WithUnitOfWorkAsync(async () =>
			{
				var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				using var reads = new FinanceSettingsReadCapture(db.Database.GetDbConnection());
				var page = await _feeCollections.GetSummaryAsync(input);
				page.TotalCount.ShouldBe(complete.TotalCount);
				page.Items.Single().ShouldBeEquivalentTo(complete.Items[0]);
				var dueTable = db.Model.FindEntityType(typeof(DueFee))!.GetTableName()!;
				var dueReads = reads.Details.Where(read => read.Sql.Contains($"\"{dueTable}\"", StringComparison.Ordinal)).ToArray();
				dueReads.ShouldNotBeEmpty();
				dueReads.ShouldAllBe(read => !read.Parameters.Contains(offPageStudentId.ToString(), StringComparison.OrdinalIgnoreCase),
					"The first page must not hydrate dues belonging only to another page.");
				dueReads.Count(read => read.Sql.Contains("\"OriginalAmount\"", StringComparison.Ordinal)).ShouldBe(1,
					"Read scoped payer identities first, then hydrate the complete due ledger once.");
				var studentTable = db.Model.FindEntityType(typeof(ShikshaMitra.Students.Student))!.GetTableName()!;
				reads.Details.ShouldContain(read => read.Sql.Contains($"\"{studentTable}\"", StringComparison.Ordinal)
					&& read.Sql.Contains("FirstName", StringComparison.Ordinal)
					&& read.Sql.Contains("LIMIT", StringComparison.OrdinalIgnoreCase),
					"The summary must page payer identities in the database before hydrating them.");
			});
		}
	}

	[Fact]
	public async Task Summary_short_roster_pages_avoid_count_but_keep_exact_total()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var (year, studentId, _, dueId, _) = await SeedStudentWithOverdueDueFeeAsync(10, true);
			var student = await _studentRepo.GetAsync(studentId);
			var assignment = (await _studentFeeStructureRepo.GetListAsync(x => x.StudentId == studentId)).Single();
			var due = await _dueFeeRepo.GetAsync(dueId);
			var stage = (await _stageRepo.GetListAsync(x => x.EducationMediumId == student.AcademicMediumId)).Single();
			await AddPolicyReadStudentAsync(student, assignment, due, stage.Id, 1);
			await AddPolicyReadStudentAsync(student, assignment, due, stage.Id, 2);

			var input = new GetFeeCollectionSummaryInput
			{
				AcademicYearId = year, BoardId = student.AcademicBoardId!.Value,
				EducationMediumId = student.AcademicMediumId, StudentRecordsOnly = true, MaxResultCount = 2,
				SkipCount = 2
			};
			await WithUnitOfWorkAsync(async () =>
			{
				var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				var studentTable = db.Model.FindEntityType(typeof(ShikshaMitra.Students.Student))!.GetTableName()!;
				using (var reads = new FinanceSettingsReadCapture(db.Database.GetDbConnection()))
				{
					var page = await _feeCollections.GetSummaryAsync(input);
					page.TotalCount.ShouldBe(3);
					page.Items.Count.ShouldBe(1);
					db.ChangeTracker.Entries<DueFee>().ShouldBeEmpty();
					reads.Commands.ShouldNotContain(sql => sql.StartsWith("SELECT COUNT(*)", StringComparison.OrdinalIgnoreCase)
						&& sql.Contains($"\"{studentTable}\"", StringComparison.Ordinal));
				}

				input.SkipCount = 4;
				var beyondLast = await _feeCollections.GetSummaryAsync(input);
				beyondLast.TotalCount.ShouldBe(3);
				beyondLast.Items.ShouldBeEmpty();
			});
		}
	}

	[Theory]
	[InlineData("asc")]
	[InlineData("desc")]
	public async Task Summary_pending_balance_sort_pages_before_hydrating_late_fees(string direction)
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var (year, studentId, _, dueId, _) = await SeedStudentWithOverdueDueFeeAsync(10, true);
			var student = await _studentRepo.GetAsync(studentId);
			var assignment = (await _studentFeeStructureRepo.GetListAsync(x => x.StudentId == studentId)).Single();
			var due = await _dueFeeRepo.GetAsync(dueId);
			var stage = (await _stageRepo.GetListAsync(x => x.EducationMediumId == student.AcademicMediumId)).Single();
			var (_, _, partlyPaid) = await AddPolicyReadStudentAsync(student, assignment, due, stage.Id, 1);
			var (_, _, fullyPaid) = await AddPolicyReadStudentAsync(student, assignment, due, stage.Id, 2);
			partlyPaid.ApplyPayment(1000m);
			fullyPaid.ApplyPayment(5000m);
			await _dueFeeRepo.UpdateAsync(partlyPaid, autoSave: true);
			await _dueFeeRepo.UpdateAsync(fullyPaid, autoSave: true);

			var input = new GetFeeCollectionSummaryInput
			{
				AcademicYearId = year, BoardId = student.AcademicBoardId!.Value,
				EducationMediumId = student.AcademicMediumId, StudentRecordsOnly = true, MaxResultCount = 100
			};
			var complete = await _feeCollections.GetSummaryAsync(input);
			var expected = (direction == "asc" ? complete.Items.OrderBy(row => row.PendingFees) :
				complete.Items.OrderByDescending(row => row.PendingFees)).ThenBy(row => row.StudentId).ToList();
			input.MaxResultCount = 1;
			input.SortBy = "pendingFees";
			input.SortOrder = direction;
			await WithUnitOfWorkAsync(async () =>
			{
				var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
				using var reads = new FinanceSettingsReadCapture(db.Database.GetDbConnection());
				var page = await _feeCollections.GetSummaryAsync(input);
				page.TotalCount.ShouldBe(3);
				page.Items.Single().ShouldBeEquivalentTo(expected[0]);
				var dueTable = db.Model.FindEntityType(typeof(DueFee))!.GetTableName()!;
				var fullDueReads = reads.Details.Where(read => read.Sql.Contains($"\"{dueTable}\"", StringComparison.Ordinal)
					&& read.Sql.Contains("\"OriginalAmount\"", StringComparison.Ordinal)).ToArray();
				fullDueReads.Length.ShouldBe(1);
				fullDueReads[0].Parameters.ShouldNotContain(expected[1].StudentId!.Value.ToString(), Case.Insensitive);
				input.SkipCount = 1;
				(await _feeCollections.GetSummaryAsync(input)).Items.Single().ShouldBeEquivalentTo(expected[1]);
			});
		}
	}
}
