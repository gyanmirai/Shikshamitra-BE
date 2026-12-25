using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.Finance.Accounts.Settings;

public class TransactionCategoryConfiguration : IEntityTypeConfiguration<TransactionCategory>
{
	public void Configure(EntityTypeBuilder<TransactionCategory> builder)
	{
		builder.ToTable("Finance_TransactionCategories", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Ignore(x => x.IsSystemCategory);
		builder.Ignore(x => x.IsPayrollCategory);
		builder.Ignore(x => x.RevisionReason);

		builder.Property(x => x.Code).HasMaxLength(AccountSettingConsts.MaxCodeLength);
		builder.Property(x => x.NormalizedCode).HasMaxLength(AccountSettingConsts.MaxCodeLength);
		builder.Property(x => x.Name).IsRequired().HasMaxLength(AccountSettingConsts.MaxNameLength);
		builder.Property(x => x.NormalizedName).HasMaxLength(AccountSettingConsts.MaxNameLength);
		builder.Property(x => x.TransactionDisplayNameOverride).HasMaxLength(AccountSettingConsts.MaxNameLength);
		builder.Property(x => x.Description).HasMaxLength(AccountSettingConsts.MaxDescriptionLength);
		builder.Property(x => x.DeactivationReason).HasMaxLength(AccountSettingConsts.MaxDeactivationReasonLength);

		const string currentFilter = "\"IsDeleted\" = false AND \"SupersededAt\" IS NULL";
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId, x.CategoryType, x.NormalizedCode })
			.IsUnique().HasFilter("\"SupersededAt\" IS NULL");
		builder.HasIndex(x => new { x.TenantId, x.AcademicYearId, x.CategoryType, x.NormalizedName })
			.IsUnique().HasFilter(currentFilter);
		builder.HasIndex(x => new { x.RevisionFamilyId, x.Version }).IsUnique()
			.HasDatabaseName("IX_Finance_TransactionCategories_FamilyVersion");
		builder.HasIndex(x => x.RevisionFamilyId).IsUnique().HasFilter(currentFilter)
			.HasDatabaseName("IX_Finance_TransactionCategories_CurrentFamily");
		builder.HasOne<AccountHead>()
			.WithMany()
			.HasForeignKey(x => x.DefaultAccountHeadId)
			.OnDelete(DeleteBehavior.Restrict);

		builder.OwnsMany(x => x.Tags, tag =>
		{
			tag.WithOwner().HasForeignKey("TransactionCategoryId");
			tag.Property(t => t.Value)
				.HasColumnName("Value")
				.HasMaxLength(Tag.MaxLength)
				.IsRequired();
			tag.ToTable(ShikshaMitraConsts.DbTablePrefix + "IncomeCategoryTags", ShikshaMitraConsts.DbSchema);
		});
	}
}
