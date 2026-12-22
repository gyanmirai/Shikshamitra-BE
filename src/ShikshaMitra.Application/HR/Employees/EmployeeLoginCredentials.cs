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

	public static string CreateTemporaryPassword()
	{
		const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789!@#$%*-_";
		string password;
		do
		{
			password = RandomNumberGenerator.GetString(alphabet, 24);
		}
		while (!password.Any(char.IsUpper) || !password.Any(char.IsLower) ||
			!password.Any(char.IsDigit) || password.All(char.IsLetterOrDigit));

		return password;
	}
}
