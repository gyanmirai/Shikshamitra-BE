using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Employees;

internal sealed class EmployeeFieldProtection
{
	private const int NonceLength = 12;
	private const int TagLength = 16;
	private const int HeaderLength = 2 + NonceLength + TagLength;
	private const byte Version = 1;

	private static readonly Lazy<EmployeeFieldProtection> Keys = new(() => new(
		Environment.GetEnvironmentVariable("SHIKSHAMITRA_HR_ACTIVE_KEY"),
		Environment.GetEnvironmentVariable("SHIKSHAMITRA_HR_LOOKUP_KEY"),
		id => Environment.GetEnvironmentVariable($"SHIKSHAMITRA_HR_KEY_{id}")));

	// EF caches the model. Resolve the current tenant and keys when converting, never while constructing the model.
	private static Guid? Tenant => AsyncLocalCurrentTenantAccessor.Instance.Current?.TenantId;
	private readonly byte active;
	private readonly byte[] lookup;
	private readonly Func<byte, string?> resolve;
	private readonly ConcurrentDictionary<byte, byte[]> encryptionKeys = new();

	internal static EmployeeFieldProtection Current => Keys.Value;

	internal EmployeeFieldProtection(string? activeId, string? lookupKey, Func<byte, string?> resolveKey)
	{
		if (!byte.TryParse(activeId, NumberStyles.None, CultureInfo.InvariantCulture, out active) || active == 0)
			throw new InvalidOperationException("An active HR encryption key ID is required.");
		lookup = ReadKey(lookupKey);
		resolve = resolveKey;
		_ = GetKey(active);
	}

	internal static ValueConverter Text(string field) => new ValueConverter<string, string>(
		value => Convert.ToBase64String(Keys.Value.Encrypt(Tenant, field, Encoding.UTF8.GetBytes(value))),
		value => Keys.Value.ReadText(Tenant, field, value));

	internal static ValueConverter<byte[], byte[]> Binary(string field) => new(
		value => Keys.Value.Encrypt(Tenant, field, value),
		value => Keys.Value.Decrypt(Tenant, field, value));

	internal static string PanLookup(Guid? tenant, string value) =>
		Keys.Value.Lookup(tenant, "PAN", value.Trim().ToUpperInvariant());

	internal static string AdharLookup(Guid? tenant, string value) =>
		Keys.Value.Lookup(tenant, "Aadhaar", value.Trim());

	internal string Lookup(Guid? tenant, string field, string value) =>
		Convert.ToHexString(HMACSHA256.HashData(lookup, Encoding.UTF8.GetBytes($"HR:{tenant:N}:{field}:{value}")));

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
			throw new CryptographicException("Invalid protected HR data.");
		using var aes = new AesGcm(GetKey(value[1]), TagLength);
		var clear = new byte[value.Length - HeaderLength];
		aes.Decrypt(value.AsSpan(2, NonceLength), value.AsSpan(HeaderLength),
			value.AsSpan(2 + NonceLength, TagLength), clear, Scope(tenant, field, value[1]));
		return clear;
	}

	private string ReadText(Guid? tenant, string field, string value)
	{
		try { return Encoding.UTF8.GetString(Decrypt(tenant, field, Convert.FromBase64String(value))); }
		catch (FormatException) { throw new CryptographicException("Invalid protected HR data."); }
	}

	private static byte[] Scope(Guid? tenant, string field, byte key) =>
		Encoding.UTF8.GetBytes($"HR:{Version}:{key}:{tenant:N}:{field}");

	private byte[] GetKey(byte id) => encryptionKeys.GetOrAdd(id, version =>
	{
		var key = ReadKey(resolve(version));
		if (CryptographicOperations.FixedTimeEquals(key, lookup))
			throw new InvalidOperationException("HR encryption and lookup keys must be independent.");
		return key;
	});

	private static byte[] ReadKey(string? encoded)
	{
		var key = new byte[32];
		if (encoded == null || !Convert.TryFromBase64String(encoded, key, out var count) || count != key.Length ||
			!key.AsSpan().ContainsAnyExcept((byte)0))
			throw new InvalidOperationException("Missing or invalid HR protection key.");
		return key;
	}
}
