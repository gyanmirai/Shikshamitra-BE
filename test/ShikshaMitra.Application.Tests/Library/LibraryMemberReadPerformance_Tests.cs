using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Library.IssueReturn;
using ShikshaMitra.Library.Members;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.Library;

public partial class LibraryStaffRecordedScope_Tests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Member_Profile_Reads_Should_Not_Load_Student_Family_Details(bool list)
	{
		using var school = LibraryCopyLifecycleTestFixture.EnterSchool(ServiceProvider);
		var fixture = await SeedStaffAsync();
		await WithUnitOfWorkAsync(async () =>
		{
			var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			using var queries = new AcademicQueryCounter(db.Database.GetDbConnection());
			var member = list
				? (await GetRequiredService<ILibraryMemberAppService>().GetListAsync(new() { Role = "Student" }))
					.Items.Single(item => item.Id == fixture.Context.StudentId)
				: await GetRequiredService<IBookIssueAppService>().GetMemberAsync(fixture.Context.StudentId);

			member.MemberName.ShouldBe("Library  Borrower");
			member.ClassDivision.ShouldBe("5");
			member.ContactNo.ShouldBe("9999999999");
			queries.ReadCommands.ShouldNotContain(sql => sql.Contains("\"StudentFamilyDetails\"", StringComparison.Ordinal));
		});
	}

	[Theory]
	[InlineData("borrowed", "AppBookIssues")]
	[InlineData("history", "AppBookIssues")]
	[InlineData("reserved", "AppBookReservations")]
	public async Task Empty_Member_Record_Pages_Should_Only_Count_Authorized_Rows(string kind, string table)
	{
		using var school = LibraryCopyLifecycleTestFixture.EnterSchool(ServiceProvider);
		var fixture = await SeedStaffAsync();
		await WithUnitOfWorkAsync(async () =>
		{
			var db = await GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
			using var queries = new AcademicQueryCounter(db.Database.GetDbConnection());
			var service = GetRequiredService<ILibraryMemberAppService>();
			var member = fixture.Context.StudentId;
			var total = kind switch
			{
				"borrowed" => (await service.GetBorrowedBooksAsync(member)).TotalCount,
				"history" => (await service.GetBorrowHistoryAsync(member)).TotalCount,
				_ => (await service.GetReservedBooksAsync(member)).TotalCount
			};

			total.ShouldBe(0);
			queries.ReadCommands.Count(sql => sql.Contains($"FROM \"{table}\"", StringComparison.Ordinal)).ShouldBe(1);
		});
	}
}
