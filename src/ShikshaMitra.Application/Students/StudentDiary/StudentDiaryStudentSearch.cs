using System;
using System.Linq;

namespace ShikshaMitra.Students.StudentDiary;

internal static class StudentDiaryStudentSearch
{
	public static IQueryable<Student> Apply(IQueryable<Student> query, string? filter)
	{
		if (string.IsNullOrWhiteSpace(filter))
			return query;

		foreach (var part in filter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
		{
			var term = part.ToLowerInvariant();
			query = query.Where(student =>
				(student.FirstName ?? "").ToLower().Contains(term) ||
				(student.MiddleName ?? "").ToLower().Contains(term) ||
				(student.LastName ?? "").ToLower().Contains(term));
		}

		return query;
	}
}
