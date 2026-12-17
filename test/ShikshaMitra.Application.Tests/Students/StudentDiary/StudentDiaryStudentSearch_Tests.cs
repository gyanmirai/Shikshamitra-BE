using System;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Students.StudentDiary;

public class StudentDiaryStudentSearch_Tests
{
	[Theory]
	[InlineData("keyur")]
	[InlineData("KEYUR")]
	[InlineData("KeYuR")]
	[InlineData("  keyur  ")]
	[InlineData("test keyur learner")]
	[InlineData(" TEST  KEYUR\tLEARNER ")]
	public void Search_matches_name_parts_without_case_or_spacing_dependencies(string filter)
	{
		var matching = Create("Test", "Keyur", "Learner");
		var other = Create("Another", null, "Learner");

		StudentDiaryStudentSearch.Apply(new[] { matching, other }.AsQueryable(), filter)
			.Select(student => student.Id).ToArray().ShouldBe(new[] { matching.Id });
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData(" \t ")]
	public void Clearing_search_preserves_the_existing_scoped_query(string? filter)
	{
		var query = new[] { Create("First", null, null), Create("Second", null, null) }.AsQueryable();

		StudentDiaryStudentSearch.Apply(query, filter).ShouldBeSameAs(query);
	}

	[Fact]
	public void Every_name_term_must_match_and_null_name_parts_are_safe()
	{
		var query = new[] { Create("Test", null, "Learner"), Create(null, null, null) }.AsQueryable();

		StudentDiaryStudentSearch.Apply(query, "test missing").ShouldBeEmpty();
		StudentDiaryStudentSearch.Apply(query, "missing").ShouldBeEmpty();
	}

	[Fact]
	public void Search_finds_matches_beyond_the_first_page_and_preserves_scope()
	{
		var standard = Guid.NewGuid();
		var matching = Create("Test", "Keyur", "Learner", standard);
		var outsideScope = Create("Test", "Keyur", "Other", Guid.NewGuid());
		var rows = Enumerable.Range(0, 30).Select(index => Create($"Learner {index}", null, null, standard))
			.Concat(new[] { matching, outsideScope }).AsQueryable();
		var scoped = rows.Where(student => student.StandardId == standard);
		var filtered = StudentDiaryStudentSearch.Apply(scoped, "keyur");

		filtered.Count().ShouldBe(1);
		filtered.OrderBy(student => student.FirstName).Skip(0).Take(25)
			.Select(student => student.Id).ToArray().ShouldBe(new[] { matching.Id });
	}

	private static Student Create(string? first, string? middle, string? last, Guid? standard = null) =>
		new(Guid.NewGuid(), Guid.NewGuid(), first, middle, last,
			Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), standard);

	[Fact]
	public void Search_translates_to_PostgreSQL_without_loading_rows_before_paging()
	{
		using var context = new SearchContext(new DbContextOptionsBuilder<SearchContext>()
			.UseNpgsql("Host=localhost;Database=search_translation_only").Options);
		var standard = Guid.NewGuid();
		var scoped = context.Set<Student>().Where(student => student.StandardId == standard);
		var sql = StudentDiaryStudentSearch.Apply(scoped, "TEST KEYUR")
			.OrderBy(student => student.FirstName).Skip(25).Take(25).ToQueryString();

		sql.ShouldContain("lower(");
		sql.ShouldContain("\"StandardId\"");
		sql.ShouldContain("LIMIT");
		sql.ShouldContain("OFFSET");
	}

	private sealed class SearchContext(DbContextOptions<SearchContext> options) : DbContext(options)
	{
		protected override void OnModelCreating(ModelBuilder modelBuilder)
		{
			var student = modelBuilder.Entity<Student>();
			student.HasKey(item => item.Id);
			var mapped = new[] { nameof(Student.Id), nameof(Student.FirstName), nameof(Student.MiddleName),
				nameof(Student.LastName), nameof(Student.StandardId) };
			foreach (var property in typeof(Student).GetProperties())
				if (!mapped.Contains(property.Name)) student.Ignore(property.Name);
		}
	}
}
