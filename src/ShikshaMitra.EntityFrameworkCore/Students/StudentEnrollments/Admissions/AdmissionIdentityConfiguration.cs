using Microsoft.EntityFrameworkCore.ChangeTracking; using Volo.Abp.Data; using ShikshaMitra.Students;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using System; using Microsoft.EntityFrameworkCore; using Microsoft.EntityFrameworkCore.Metadata; using Microsoft.EntityFrameworkCore.Metadata.Builders; using ShikshaMitra.Students.StudentEnrollments.Admissions; using Volo.Abp.EntityFrameworkCore.Modeling;
namespace ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Admissions;
public class AdmissionIdentityConfiguration : IEntityTypeConfiguration<AdmissionFamily>, IEntityTypeConfiguration<AdmissionGuardian>, IEntityTypeConfiguration<AdmissionApplicant>
{
	public void Configure(EntityTypeBuilder<AdmissionFamily> b) { b.ToTable(ShikshaMitraConsts.DbTablePrefix + "AdmissionFamilies", ShikshaMitraConsts.DbSchema); b.ConfigureByConvention(); b.ConfigureSoftDeleteDefault(); b.Property(x => x.FamilyNumber).IsRequired().HasMaxLength(64); b.HasIndex(x => new { x.TenantId, x.FamilyNumber }).IsUnique(); }
	void IEntityTypeConfiguration<AdmissionGuardian>.Configure(EntityTypeBuilder<AdmissionGuardian> b) { b.ToTable(ShikshaMitraConsts.DbTablePrefix + "AdmissionGuardians", ShikshaMitraConsts.DbSchema); b.ConfigureByConvention(); b.ConfigureSoftDeleteDefault(); b.Property(x => x.FirstName).IsRequired().HasMaxLength(128); b.Property(x => x.Mobile).IsRequired().HasMaxLength(32); b.Property(x => x.Email).HasMaxLength(256); b.HasIndex(x => new { x.TenantId, x.Mobile }); }
	void IEntityTypeConfiguration<AdmissionApplicant>.Configure(EntityTypeBuilder<AdmissionApplicant> b)
	{
		b.ToTable(ShikshaMitraConsts.DbTablePrefix + "AdmissionApplicants", ShikshaMitraConsts.DbSchema,
			table => table.HasCheckConstraint("CK_AdmissionApplicants_ReservedStudentId",
				"\"ReservedStudentId\" <> '00000000-0000-0000-0000-000000000000'"));
		b.ConfigureByConvention();
		b.ConfigureSoftDeleteDefault();
		var extras = b.Property(x => x.ExtraProperties);
		var extraConverter = extras.Metadata.GetValueConverter()
			?? throw new InvalidOperationException("Admission applicant extra-property storage must have a converter.");
		var comparer = new ValueComparer<ExtraPropertyDictionary>(
			(left, right) => ExtraPropertiesEqual(extraConverter, left, right),
			value => (NormalizeExtraPropertiesJson(extraConverter, (string?)extraConverter.ConvertToProvider(value)) ?? "").GetHashCode(StringComparison.Ordinal),
			value => (ExtraPropertyDictionary)extraConverter.ConvertFromProvider(extraConverter.ConvertToProvider(value))!);
		extras.HasConversion(extraConverter.ComposeWith(StudentFieldProtection.Text("Admission.Applicant.Extras"))).Metadata.SetValueComparer(comparer);
		b.PrimitiveCollection<string[]>(AdmissionApplicantContactLookup.Column).IsRequired();
		b.HasIndex(AdmissionApplicantContactLookup.Column).HasMethod("gin").HasDatabaseName("IX_AdmissionApplicant_ParentContactLookupKeys");
		b.Property(x => x.FirstName).IsRequired().HasMaxLength(128);
		b.Property(x => x.LastName).HasMaxLength(128);
		b.Property(x => x.AddressLine1).HasMaxLength(256);
		b.Property(x => x.AddressLine2).HasMaxLength(256);
		b.Property(x => x.City).HasMaxLength(128);
		b.Property(x => x.State).HasMaxLength(128);
		b.Property(x => x.Country).HasMaxLength(128);
		b.Property(x => x.PostalCode).HasMaxLength(32);
		b.Property(x => x.ReservedStudentId).IsRequired().ValueGeneratedNever()
			.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
		// Student primary keys are global; reservations stay unique across tenants and deleted applicants.
		b.HasIndex(x => x.ReservedStudentId).IsUnique()
			.HasDatabaseName("UX_AdmissionApplicants_ReservedStudentId");
		b.HasIndex(x => new { x.TenantId, x.FamilyId });
	}

	private static bool ExtraPropertiesEqual(ValueConverter converter, ExtraPropertyDictionary? left, ExtraPropertyDictionary? right)
	{
		var leftJson = (string?)converter.ConvertToProvider(left);
		var rightJson = (string?)converter.ConvertToProvider(right);
		if (string.Equals(leftJson, rightJson, StringComparison.Ordinal)) return true;
		return string.Equals(NormalizeExtraPropertiesJson(converter, leftJson),
			NormalizeExtraPropertiesJson(converter, rightJson), StringComparison.Ordinal);
	}

	// ABP's JSON converter can infer typed values such as dates when it creates a
	// snapshot. Compare the normalized storage representation so an unchanged
	// value cannot continually put the applicant back into the Modified state.
	private static string? NormalizeExtraPropertiesJson(ValueConverter converter, string? json) =>
		json == null ? null : (string?)converter.ConvertToProvider(converter.ConvertFromProvider(json));
}
