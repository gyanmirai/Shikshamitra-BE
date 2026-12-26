using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore.HR.Employees;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Reports;
using ShikshaMitra.Security.Permissions;
using ShikshaMitra.Security.UserScope;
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
			Assert.NotNull(directory.GetRelationalModel());
			Type[] required = [typeof(IdentityUser), typeof(IdentityRole), typeof(IdentityUserRole),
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
	public async Task Directory_rejects_a_changed_identity_before_persistence()
	{
		await EmployeeDirectoryRead.RunAsync(async () =>
		{
			using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>().UseNpgsql().Options);
			db.Users.Add(new IdentityUser(Guid.NewGuid(), "reader", "reader@example.invalid", Guid.NewGuid()));
			Assert.Throws<NotSupportedException>(() => db.SaveChanges());
			await Assert.ThrowsAsync<NotSupportedException>(() => db.SaveChangesAsync());
		});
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