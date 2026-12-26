using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using ShikshaMitra.EntityFrameworkCore.HR.Employees;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.Students.Portal;
using Volo.Abp.Identity;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore;

public class EmployeeDirectoryModel_Tests
{
	[Fact]
	public async Task Directory_keeps_identity_school_filters_and_column_mappings_separate_from_the_full_model()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		var options = new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql().Options;
		using var ordinary = new ShikshaMitraDbContext(options);
		var full = ordinary.Model;
		Assert.NotNull(full.FindEntityType(typeof(HrReportRun)));
		await EmployeeDirectoryRead.RunAsync(async () =>
		{
			using var db = new ShikshaMitraDbContext(options);
			var directory = db.Model;
			Assert.NotSame(full, directory);
			Assert.Null(directory.FindEntityType(typeof(HrReportRun)));
			Assert.Null(directory.FindEntityType(typeof(StudentContactDetail)));
			Assert.Null(directory.FindEntityType(typeof(StudentFamilyDetail)));
			Assert.NotNull(directory.GetRelationalModel());
			Type[] required = [typeof(IdentityUser), typeof(IdentityRole), typeof(IdentityUserRole),
				typeof(IdentitySecurityLog), typeof(IdentitySession), typeof(IdentityUserToken), typeof(IdentityUserPasswordHistory),
				typeof(Student), typeof(StudentPortalAccountLink), typeof(StudentAppAccessRestriction),
				typeof(UserPermissionDeny), typeof(UserScopeAssignment), typeof(Employee)];
			foreach (var type in required)
				Assert.NotNull(directory.FindEntityType(type));

			foreach (var entity in directory.GetEntityTypes())
			{
				// Shared owned types have a navigation-qualified name in the full model.
				var expected = entity.FindOwnership()?.PrincipalToDependent is { } navigation
					? full.FindEntityType(navigation.DeclaringEntityType.ClrType)!.FindNavigation(navigation.Name)!.TargetEntityType
					: full.FindEntityType(entity.Name)!;
				Assert.NotNull(expected);
				Assert.Equal(expected.GetSchema(), entity.GetSchema());
				Assert.Equal(expected.GetTableName(), entity.GetTableName());
				Assert.Equal(expected.GetDeclaredQueryFilters().Select(f => f.Expression?.ToString()),
					entity.GetDeclaredQueryFilters().Select(f => f.Expression?.ToString()));
				foreach (var column in entity.GetProperties())
				{
					var original = expected.FindProperty(column.Name)!;
					Assert.NotNull(original);
					Assert.Equal(original.GetColumnName(), column.GetColumnName());
					Assert.Equal(original.GetColumnType(), column.GetColumnType());
					Assert.Equal(original.GetValueConverter()?.GetType(), column.GetValueConverter()?.GetType());
				}
			}

			await Task.Yield();
			using var nested = new ShikshaMitraDbContext(options);
			Assert.Same(directory, nested.Model);
		});
		using var after = new ShikshaMitraDbContext(options);
		Assert.Same(full, after.Model);
	}

	[Fact]
	public async Task Password_grant_shares_mappings_with_the_next_read_but_neither_can_change_roles()
	{
		var options = new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql().Options;
		var host = new EmployeeDirectoryRead();
		using var ordinary = new ShikshaMitraDbContext(options);
		IModel? prepared = null;
		await EmployeeDirectoryRead.RunPasswordGrantAsync(async () =>
		{
			using var grant = new ShikshaMitraDbContext(options);
			prepared = grant.Model;
			Assert.NotSame(ordinary.Model, prepared);
			grant.ChangeTracker.AutoDetectChangesEnabled = false;
			var role = new IdentityRole(Guid.NewGuid(), "reader", Guid.NewGuid());
			grant.Roles.Attach(role);
			grant.Entry(role).Property(x => x.Name).CurrentValue = "changed";
			Assert.Throws<NotSupportedException>(() => grant.SaveChanges());
			await Assert.ThrowsAsync<NotSupportedException>(() => grant.SaveChangesAsync());
			host.SignInCompleted();
		});
		await host.RunRequestAsync(async () =>
		{
			using var read = new ShikshaMitraDbContext(options);
			Assert.Same(prepared, read.Model);
			await Assert.ThrowsAsync<InvalidOperationException>(() => EmployeeDirectoryRead.RunPasswordGrantAsync(() => Task.CompletedTask));
			read.Roles.Add(new IdentityRole(Guid.NewGuid(), "reader", Guid.NewGuid()));
			await Assert.ThrowsAsync<NotSupportedException>(() => read.SaveChangesAsync());
		});
		using var after = new ShikshaMitraDbContext(options);
		Assert.Same(ordinary.Model, after.Model);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Only_a_prior_sign_in_reuses_the_identity_model_and_both_read_paths_reject_writes(bool signInFirst)
	{
		var options = new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql().Options;
		using var ordinary = new ShikshaMitraDbContext(options);
		var full = ordinary.Model;
		var host = new EmployeeDirectoryRead();
		if (signInFirst) host.SignInCompleted();

		await host.RunRequestAsync(async () =>
		{
			using var db = new ShikshaMitraDbContext(options);
			if (signInFirst) Assert.Same(full, db.Model);
			else Assert.NotSame(full, db.Model);
			db.Users.Add(new IdentityUser(Guid.NewGuid(), "reader", "reader@example.invalid", Guid.NewGuid()));
			Assert.Throws<NotSupportedException>(() => db.SaveChanges());
			await Assert.ThrowsAsync<NotSupportedException>(() => db.SaveChangesAsync());

			// A grant that finishes while a read is running must not switch its nested units or later reads.
			host.SignInCompleted();
			await Task.Yield();
			using var nested = new ShikshaMitraDbContext(options);
			Assert.Same(db.Model, nested.Model);
		});
		await host.RunRequestAsync(() =>
		{
			using var next = new ShikshaMitraDbContext(options);
			Assert.Equal(signInFirst, ReferenceEquals(full, next.Model));
			return Task.CompletedTask;
		});
		Assert.False(EmployeeDirectoryRead.IsActive);
	}

	[Fact]
	public async Task Failed_requests_restore_normal_model_selection_even_in_captured_execution_contexts()
	{
		var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		Task<bool>? child = null;
		await Assert.ThrowsAsync<OperationCanceledException>(() => EmployeeDirectoryRead.RunAsync(() =>
		{
			Assert.True(EmployeeDirectoryRead.IsActive);
			child = Task.Run(async () =>
			{
				await completed.Task;
				return EmployeeDirectoryRead.IsActive;
			});
			throw new OperationCanceledException();
		}));
		completed.SetResult();
		Assert.False(EmployeeDirectoryRead.IsActive);
		Assert.False(await child!);
	}
}