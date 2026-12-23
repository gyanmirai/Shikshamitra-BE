using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ShikshaMitra.Controllers.HR.Employees;

internal static class EmployeeProfileRevision
{
	public static void SetRevision(this HttpResponse response, string revision)
	{
		response.Headers.ETag = revision;
		response.Headers.CacheControl = "private, no-store";
	}

	public static IActionResult? CheckRevision(this HttpRequest request, string current)
	{
		var expected = request.Headers.IfMatch.ToString();
		if (expected == current) return null;
		return new ObjectResult(new { message = "Staff information changed. Review the latest record before saving." })
		{
			StatusCode = string.IsNullOrWhiteSpace(expected)
				? StatusCodes.Status428PreconditionRequired : StatusCodes.Status412PreconditionFailed
		};
	}
}
