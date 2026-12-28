using System;
using System.Security.Cryptography;

namespace ShikshaMitra;

public static class StudentTestKeys
{
	static StudentTestKeys()
	{
		Environment.SetEnvironmentVariable("SHIKSHAMITRA_STUDENT_ACTIVE_KEY", "1");
		Environment.SetEnvironmentVariable("SHIKSHAMITRA_STUDENT_KEY_1", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
		Environment.SetEnvironmentVariable("SHIKSHAMITRA_STUDENT_LOOKUP_KEY", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
	}

	public static void Initialize() { }
}
