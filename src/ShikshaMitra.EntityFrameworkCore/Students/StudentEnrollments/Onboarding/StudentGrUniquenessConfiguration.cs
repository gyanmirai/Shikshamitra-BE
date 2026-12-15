using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.Modeling;

namespace ShikshaMitra.EntityFrameworkCore.Students.StudentEnrollments.Onboarding;

public class StudentGrUniquenessConfiguration : IEntityTypeConfiguration<StudentGrUniquenessPolicy>
{
	public void Configure(EntityTypeBuilder<StudentGrUniquenessPolicy> builder)
	{
		builder.ToTable(ShikshaMitraConsts.DbTablePrefix + "StudentGrUniquenessPolicies", ShikshaMitraConsts.DbSchema);
		builder.ConfigureByConvention();
		builder.Property(x => x.BoardKey).IsRequired().HasMaxLength(150);
		builder.HasIndex(x => new { x.TenantId, x.BoardKey }).IsUnique().AreNullsDistinct(false);
	}
}

public class EfCoreStudentGrUniquenessLock(IDbContextProvider<ShikshaMitraDbContext> provider)
	: IStudentGrUniquenessLock, ITransientDependency
{
	public async Task AcquireAsync(Guid? tenantId)
	{
		var db = await provider.GetDbContextAsync();
		if (db.Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL") return;
		if (db.Database.CurrentTransaction == null)
			throw new InvalidOperationException("GR number changes require a transactional unit of work.");
		await db.Database.ExecuteSqlInterpolatedAsync($"SELECT app_student_gr_lock({tenantId}::uuid)");
	}
}
