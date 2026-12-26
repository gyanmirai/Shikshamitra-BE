using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ShikshaMitra.EntityFrameworkCore;

internal class FieldProtection
{
	private const int NonceLength = 12;
	private const int TagLength = 16;
	private const int HeaderLength = 2 + NonceLength + TagLength;
	private const byte Version = 1;

	private readonly string domain;
	private readonly byte active;
	private readonly byte[] lookup;
	private readonly Func<byte, string?> resolve;
	private readonly ConcurrentDictionary<byte, byte[]> encryptionKeys = new();

	internal FieldProtection(string domain, string? activeId, string? lookupKey, Func<byte, string?> resolveKey)
	{
		this.domain = domain;
		if (!byte.TryParse(activeId, NumberStyles.None, CultureInfo.InvariantCulture, out active) || active == 0)
			throw new InvalidOperationException($"An active {domain} encryption key ID is required.");
		lookup = ReadKey(lookupKey);
		resolve = resolveKey;
		_ = GetKey(active);
	}

	internal string Lookup(Guid? tenant, string field, string value) =>
		Convert.ToHexString(HMACSHA256.HashData(lookup, Encoding.UTF8.GetBytes($"{domain}:{tenant:N}:{field}:{value}")));

	internal byte[] Encrypt(Guid? tenant, string field, byte[] clear)
	{
		var result = new byte[HeaderLength + clear.Length];
		result[0] = Version;
		result[1] = active;
		var nonce = result.AsSpan(2, NonceLength);
		RandomNumberGenerator.Fill(nonce);
		using var aes = new AesGcm(GetKey(active), TagLength);
		aes.Encrypt(nonce, clear, result.AsSpan(HeaderLength), result.AsSpan(2 + NonceLength, TagLength),
			Scope(tenant, field, active));
		return result;
	}

	internal byte[] Decrypt(Guid? tenant, string field, byte[] value)
	{
		if (value.Length < HeaderLength || value[0] != Version || value[1] == 0)
			throw new CryptographicException($"Invalid protected {domain} data.");
		using var aes = new AesGcm(GetKey(value[1]), TagLength);
		var clear = new byte[value.Length - HeaderLength];
		aes.Decrypt(value.AsSpan(2, NonceLength), value.AsSpan(HeaderLength),
			value.AsSpan(2 + NonceLength, TagLength), clear, Scope(tenant, field, value[1]));
		return clear;
	}

	internal string ReadText(Guid? tenant, string field, string value)
	{
		try { return Encoding.UTF8.GetString(Decrypt(tenant, field, Convert.FromBase64String(value))); }
		catch (FormatException) { throw new CryptographicException($"Invalid protected {domain} data."); }
	}

	private byte[] Scope(Guid? tenant, string field, byte key) =>
		Encoding.UTF8.GetBytes($"{domain}:{Version}:{key}:{tenant:N}:{field}");

	private byte[] GetKey(byte id) => encryptionKeys.GetOrAdd(id, version =>
	{
		var key = ReadKey(resolve(version));
		if (CryptographicOperations.FixedTimeEquals(key, lookup))
			throw new InvalidOperationException($"{domain} encryption and lookup keys must be independent.");
		return key;
	});

	private byte[] ReadKey(string? encoded)
	{
		var key = new byte[32];
		if (encoded == null || !Convert.TryFromBase64String(encoded, key, out var count) || count != key.Length ||
			!key.AsSpan().ContainsAnyExcept((byte)0))
			throw new InvalidOperationException($"Missing or invalid {domain} protection key.");
		return key;
	}
}
