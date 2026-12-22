using System.Linq;
using System.Security.Cryptography;

namespace ShikshaMitra.HR.Employees;

internal static class EmployeeLoginCredentials
{
	public static string CreateUsername(string? firstName)
	{
		// Identity is created before employee code allocation. Keep this name stable across code retries.
		var prefix = new string((firstName ?? "").Where(char.IsAsciiLetter).Take(8).ToArray()).ToLowerInvariant();
		if (prefix.Length == 0)
			prefix = "emp";

		var suffix = RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyz23456789", 8);
		return $"{prefix}-{suffix}";
	}
}
