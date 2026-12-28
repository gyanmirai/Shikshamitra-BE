using System;
using System.Text;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using ShikshaMitra.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Employees;

internal sealed class EmployeeFieldProtection : FieldProtection
{
	private static readonly Lazy<EmployeeFieldProtection> Keys = new(() => new(
		Environment.GetEnvironmentVariable("SHIKSHAMITRA_HR_ACTIVE_KEY"),
		Environment.GetEnvironmentVariable("SHIKSHAMITRA_HR_LOOKUP_KEY"),
		id => Environment.GetEnvironmentVariable($"SHIKSHAMITRA_HR_KEY_{id}")));

	// EF caches the model. Resolve the current tenant and keys when converting, never while constructing the model.
	private static Guid? Tenant => AsyncLocalCurrentTenantAccessor.Instance.Current?.TenantId;
	internal static EmployeeFieldProtection Current => Keys.Value;

	internal EmployeeFieldProtection(string? activeId, string? lookupKey, Func<byte, string?> resolveKey)
		: base("HR", activeId, lookupKey, resolveKey) { }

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
}
