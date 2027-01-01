using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore;

public class EmployeeDirectoryModel_Tests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Each_context_has_stable_mappings_and_school_filters_in_either_order(bool signInFirst)
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var ordinary = new ShikshaMitraDbContext(Options<ShikshaMitraDbContext>());
		using var authentication = new AuthenticationDbContext(Options<AuthenticationDbContext>());
		using var directory = new EmployeeDirectoryDbContext(Options<EmployeeDirectoryDbContext>());
		var first = signInFirst ? authentication.Model : directory.Model;
		var second = signInFirst ? directory.Model : authentication.Model;
		Assert.NotSame(first, second);
		Assert.NotNull(ordinary.Model.FindEntityType(typeof(HrReportRun)));
		Assert.Null(directory.Model.FindEntityType(typeof(Student)));
		Assert.Null(directory.Model.FindEntityType(typeof(UserPermissionDeny)));
		Assert.Null(authentication.Model.FindEntityType(typeof(Employee)));
		Assert.Null(authentication.Model.FindEntityType(typeof(UserScopeAssignment)));
		Type[] identity = [typeof(IdentityUser), typeof(IdentityRole), typeof(IdentityUserRole),
			typeof(IdentitySecurityLog), typeof(IdentitySession), typeof(IdentityUserToken), typeof(IdentityUserPasswordHistory),
			typeof(Student), typeof(StudentPortalAccountLink), typeof(StudentAppAccessRestriction), typeof(UserPermissionDeny)];
		foreach (var type in identity) Assert.NotNull(authentication.Model.FindEntityType(type));
		Type[] staff = [typeof(IdentityUser), typeof(IdentityRole), typeof(IdentityUserRole), typeof(UserScopeAssignment), typeof(Employee),
			typeof(SchoolIdentityProfile), typeof(SchoolIdentityAsset), typeof(AppraisalCycle), typeof(StaffAppraisal)];
		foreach (var type in staff) Assert.NotNull(directory.Model.FindEntityType(type));
		Assert.Null(directory.Model.FindEntityType(typeof(SchoolIdentityRevision)));

		VerifyMappings(ordinary.Model, authentication.Model, nameof(AuthenticationDbContext));
		VerifyMappings(ordinary.Model, directory.Model, nameof(EmployeeDirectoryDbContext));
		using var nextGrant = new AuthenticationDbContext(Options<AuthenticationDbContext>());
		using var nextRead = new EmployeeDirectoryDbContext(Options<EmployeeDirectoryDbContext>());
		using var nextWrite = new ShikshaMitraDbContext(Options<ShikshaMitraDbContext>());
		Assert.Same(authentication.Model, nextGrant.Model);
		Assert.Same(directory.Model, nextRead.Model);
		Assert.Same(ordinary.Model, nextWrite.Model);
	}

	internal static void VerifyMappings(IModel full, IModel model, string contextName, Type? extraTenantFilter = null)
	{
		Assert.NotSame(full, model);
		Assert.Null(model.FindEntityType(typeof(HrReportRun)));
		Assert.Null(model.FindEntityType(typeof(StudentContactDetail)));
		Assert.Null(model.FindEntityType(typeof(StudentFamilyDetail)));
		Assert.NotNull(model.GetRelationalModel());
		foreach (var entity in model.GetEntityTypes())
		{
			// Shared owned types have a navigation-qualified name in the full model.
			var expected = entity.FindOwnership()?.PrincipalToDependent is { } navigation
				? full.FindEntityType(navigation.DeclaringEntityType.ClrType)!.FindNavigation(navigation.Name)!.TargetEntityType
				: full.FindEntityType(entity.Name)!;
			Assert.NotNull(expected);
			Assert.Equal(expected.GetSchema(), entity.GetSchema());
			Assert.Equal(expected.GetTableName(), entity.GetTableName());
			if (entity.ClrType == extraTenantFilter && !expected.GetDeclaredQueryFilters().Any())
			{
				var filter = Assert.Single(entity.GetDeclaredQueryFilters()).Expression!.ToString();
				Assert.Contains("IsMultiTenantFilterEnabled", filter);
				Assert.Contains("CurrentTenantId", filter);
			}
			else
			{
				Assert.Equal(expected.GetDeclaredQueryFilters().Select(f => f.Expression?.ToString()),
					entity.GetDeclaredQueryFilters().Select(f => f.Expression?.ToString()
						.Replace(contextName, nameof(ShikshaMitraDbContext))));
			}
			foreach (var column in entity.GetProperties())
			{
				var original = expected.FindProperty(column.Name)!;
				Assert.NotNull(original);
				Assert.Equal(original.GetColumnName(), column.GetColumnName());
				Assert.Equal(original.GetColumnType(), column.GetColumnType());
				Assert.Equal(original.GetValueConverter()?.GetType(), column.GetValueConverter()?.GetType());
			}
		}
	}

	[Fact]
	public async Task Directory_rejects_pending_changes_and_accepts_empty_read_unit_completion()
	{
		using var db = new EmployeeDirectoryDbContext(Options<EmployeeDirectoryDbContext>());
		Assert.Equal(0, await db.SaveChangesAsync());
		db.ChangeTracker.AutoDetectChangesEnabled = false;
		var role = new IdentityRole(Guid.NewGuid(), "reader", Guid.NewGuid());
		db.Attach(role);
		db.Entry(role).Property(x => x.Name).CurrentValue = "changed";
		Assert.Throws<NotSupportedException>(() => db.SaveChanges());
		await Assert.ThrowsAsync<NotSupportedException>(() => db.SaveChangesAsync());
	}

	[Fact]
	public async Task Authentication_cannot_modify_denials()
	{
		using var db = new AuthenticationDbContext(Options<AuthenticationDbContext>());
		db.Add(new UserPermissionDeny(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "test"));
		Assert.Throws<NotSupportedException>(() => db.SaveChanges());
		await Assert.ThrowsAsync<NotSupportedException>(() => db.SaveChangesAsync());
	}

	private static DbContextOptions<T> Options<T>() where T : DbContext => new DbContextOptionsBuilder<T>().UseNpgsql().Options;
}
