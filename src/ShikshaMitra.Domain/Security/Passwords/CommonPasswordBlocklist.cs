using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ShikshaMitra.Security.Passwords;

internal static class CommonPasswordBlocklist
{
	private const int FingerprintSize = 16;
	private const string Resource = "ShikshaMitra.Security.Passwords.Assets.common-passwords.sha256-128";
	private static readonly Lazy<byte[]> Fingerprints = new(LoadFingerprints);

	internal static int Count => Fingerprints.Value.Length / FingerprintSize;

	internal static bool Contains(string password)
	{
		var bytes = Fingerprints.Value;
		var digest = SHA256.HashData(Encoding.UTF8.GetBytes(password.ToLowerInvariant()));
		var fingerprint = digest.AsSpan(0, FingerprintSize);
		var low = 0;
		var high = Count - 1;
		while (low <= high)
		{
			var middle = low + (high - low) / 2;
			var comparison = fingerprint.SequenceCompareTo(bytes.AsSpan(middle * FingerprintSize, FingerprintSize));
			if (comparison == 0) return true;
			if (comparison < 0) high = middle - 1;
			else low = middle + 1;
		}
		return false;
	}

	private static byte[] LoadFingerprints()
	{
		using var resource = typeof(CommonPasswordBlocklist).Assembly.GetManifestResourceStream(Resource)
			?? throw new InvalidOperationException("The embedded common-password blocklist is missing.");
		using var output = new MemoryStream();
		resource.CopyTo(output);
		var bytes = output.ToArray();
		if (bytes.Length % FingerprintSize != 0 || bytes.Length / FingerprintSize < 3000)
			throw new InvalidOperationException("The embedded common-password blocklist is invalid.");
		return bytes;
	}
}
