using System;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Students.Compliance;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Students;

public sealed class StudentFieldProtection : IStudentIdentityProtection, ITransientDependency
{
	private static readonly Lazy<FieldProtection> Keys = new(() => new(
		"Student",
		Environment.GetEnvironmentVariable("SHIKSHAMITRA_STUDENT_ACTIVE_KEY"),
		Environment.GetEnvironmentVariable("SHIKSHAMITRA_STUDENT_LOOKUP_KEY"),
		id => Environment.GetEnvironmentVariable($"SHIKSHAMITRA_STUDENT_KEY_{id}")));

	internal static FieldProtection Current => Keys.Value;
	private static Guid? Tenant => AsyncLocalCurrentTenantAccessor.Instance.Current?.TenantId;

	public string ProtectAadhaar(Guid? tenantId, string digits) =>
		ProtectText(tenantId, "Identity.Aadhaar", digits);

	public string AadhaarLookup(Guid? tenantId, string digits) =>
		Current.Lookup(tenantId, "Aadhaar", digits);

	public string SnapshotLookup(Guid? tenantId, string canonicalJson) =>
		Current.Lookup(tenantId, "Records.Snapshot", canonicalJson);

	internal static string ProtectText(Guid? tenantId, string field, string clear) =>
		Convert.ToBase64String(Current.Encrypt(tenantId, field, Encoding.UTF8.GetBytes(clear)));

	internal static string ReadText(Guid? tenantId, string field, string protectedValue) =>
		Current.ReadText(tenantId, field, protectedValue);

	internal static ValueConverter Text(string field) => new ValueConverter<string, string>(
		value => ProtectText(Tenant, field, value),
		value => ReadText(Tenant, field, value));

	// Keep PostgreSQL jsonb columns valid JSON while the contents remain encrypted.
	internal static ValueConverter Json(string field) => new ValueConverter<string, string>(
		value => JsonSerializer.Serialize(ProtectText(Tenant, field, value), (JsonSerializerOptions?)null),
		value => ReadText(Tenant, field, JsonSerializer.Deserialize<string>(value, (JsonSerializerOptions?)null)!));
}
