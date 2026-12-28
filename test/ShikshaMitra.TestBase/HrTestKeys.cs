using System;
using System.Security.Cryptography;

namespace ShikshaMitra;

public static class HrTestKeys
{
	static HrTestKeys()
	{
		Environment.SetEnvironmentVariable("SHIKSHAMITRA_HR_ACTIVE_KEY", "1");
		Environment.SetEnvironmentVariable("SHIKSHAMITRA_HR_KEY_1", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
		Environment.SetEnvironmentVariable("SHIKSHAMITRA_HR_LOOKUP_KEY", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
	}

	public static void Initialize() { StudentTestKeys.Initialize(); }
}
