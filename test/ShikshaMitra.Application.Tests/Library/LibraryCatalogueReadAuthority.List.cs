using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Members;
using ShikshaMitra.Library.Shared;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Library;

public partial class LibraryCatalogueReadAuthority_Tests
{
	[Fact]
	public async Task List_Should_Check_The_Selected_Year_And_Include_Stock_From_Other_Years_Of_This_School()
	{
		using var school = LibraryCopyLifecycleTestFixture.EnterSchool(ServiceProvider);
		var context = await WithUnitOfWorkAsync(() => LibraryPolicyTestFixture.SeedAsync(ServiceProvider));
		await ReplaceAssignmentsAsync(context.YearId);
		var catalogue = GetRequiredService<IBookAppService>();

		await WithUnitOfWorkAsync(async () =>
		{
			var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			using var queries = new AcademicQueryCounter(db.Database.GetDbConnection());
			var page = await catalogue.GetListAsync(context.YearId, pageSize: 1, search: "school AUTHOR", alphabet: "p");

			page.TotalCount.ShouldBe(1);
			var row = page.Items.Single();
			row.Id.ShouldBe(context.BookId);
			row.NumberOfCopies.ShouldBe(1);
			row.PriceText.ShouldBe("100.00");
			queries.ReadCommands.Count(sql => sql.Contains("\"AppBooks\"", StringComparison.Ordinal) ||
				sql.Contains("\"AppBookCopies\"", StringComparison.Ordinal)).ShouldBe(2);
			db.ChangeTracker.Entries<Book>().ShouldBeEmpty();
		});

		var denied = await Should.ThrowAsync<BusinessException>(() => catalogue.GetListAsync(context.OriginYearId));
		denied.Code.ShouldBe(UserScopeErrorCodes.AccessDenied);
		await ReplaceAssignmentsAsync(null);
		(await Should.ThrowAsync<BusinessException>(() => catalogue.GetListAsync(context.YearId)))
			.Code.ShouldBe(UserScopeErrorCodes.AccessDenied);
	}

	[Fact]
	public async Task Catalogue_And_Roster_Should_Isolate_Matching_Titles_And_Borrowers_Across_Schools()
	{
		using var school = LibraryCopyLifecycleTestFixture.EnterSchool(ServiceProvider);
		var local = await WithUnitOfWorkAsync(() => LibraryCopyLifecycleTestFixture.SeedAsync(ServiceProvider));
		var catalogue = GetRequiredService<IBookAppService>();
		var roster = GetRequiredService<ILibraryMemberAppService>();
		using (LibraryCopyLifecycleTestFixture.EnterSchool(ServiceProvider))
		{
			var other = await WithUnitOfWorkAsync(() => LibraryCopyLifecycleTestFixture.SeedAsync(ServiceProvider, onLoan: true));
			await AssertOnlySchoolAsync(other);
			var denied = await Should.ThrowAsync<BusinessException>(() => catalogue.GetListAsync(local.Catalog.YearId));
			denied.Code.ShouldBe(UserScopeErrorCodes.AccessDenied);
		}
		await AssertOnlySchoolAsync(local);

		async Task AssertOnlySchoolAsync(LibraryCopyLifecycleTestContext expected)
		{
			var books = await catalogue.GetListAsync(expected.Catalog.YearId, search: "library");
			books.TotalCount.ShouldBe(1);
			books.Items.Single().Id.ShouldBe(expected.Catalog.BookId);
			books.Items.Single().NumberOfCopies.ShouldBe(1);

			var members = await roster.GetListAsync(new GetLibraryMembersInput { Search = "Borrower", Role = "Student" });
			members.TotalCount.ShouldBe(1);
			members.Items.Single().Id.ShouldBe(expected.StudentId);
			members.Items.Single().Statistics.CurrentIssue.ShouldBe(expected.LoanId.HasValue ? 1 : 0);

			await WithUnitOfWorkAsync(async () =>
			{
				var circulation = GetRequiredService<ILibraryCirculationQuery>();
				var loans = await circulation.GetLoansAsync();
				var charges = await circulation.GetChargesAsync();
				(await loans.Select(row => (Guid?)row.Id).SingleOrDefaultAsync()).ShouldBe(expected.LoanId);
				(await charges.Select(row => (Guid?)row.Id).SingleOrDefaultAsync()).ShouldBe(expected.ChargeId);
			});

			var detail = await catalogue.GetAsync(expected.Catalog.BookId);
			detail.Category.Id.ShouldBe(expected.Catalog.CategoryId);
			detail.Category.Name.ShouldStartWith("Reading ");
			var copy = detail.Copies.Single();
			copy.CopyId.ShouldBe(expected.Catalog.CopyId);
			copy.Section.Name.ShouldBe("Main Library");
			copy.Shelf.Name.ShouldBe("A1");
			var borrowed = await roster.GetBorrowedBooksAsync(expected.StudentId);
			borrowed.TotalCount.ShouldBe(expected.LoanId.HasValue ? 1 : 0);
			if (expected.LoanId.HasValue)
				borrowed.Items.Single().CopyId.ShouldBe(expected.Catalog.CopyId);
		}
	}

	[Fact]
	public async Task Out_Of_Range_Catalogue_Pages_Should_Keep_The_Total_Without_Repeating_The_First_Page()
	{
		using var school = LibraryCopyLifecycleTestFixture.EnterSchool(ServiceProvider);
		var context = await WithUnitOfWorkAsync(() => LibraryPolicyTestFixture.SeedAsync(ServiceProvider));
		var page = await GetRequiredService<IBookAppService>().GetListAsync(context.YearId,
			page: int.MaxValue, pageSize: 100, search: "Persistent library title");

		page.TotalCount.ShouldBe(1);
		page.Items.ShouldBeEmpty();
	}
}
