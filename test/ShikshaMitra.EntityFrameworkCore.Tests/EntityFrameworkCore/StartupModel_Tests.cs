using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Onboarding;
using ShikshaMitra.HR.Employees.Settings;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Reports;
using Volo.Abp.Data;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore;

public class StartupModel_Tests
{
	[Fact]
	public void Mapped_types_do_not_depend_on_removed_property_attribute_conventions()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql().Options);
		Type[] attributes = [typeof(BackingFieldAttribute), typeof(MaxLengthAttribute), typeof(PrecisionAttribute),
			typeof(StringLengthAttribute), typeof(UnicodeAttribute), typeof(ColumnAttribute), typeof(CommentAttribute)];
		const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
		var members = db.Model.GetEntityTypes()
			.SelectMany(entity => entity.GetFlattenedProperties())
			.Select(property => property.DeclaringType.ClrType).Distinct()
			.SelectMany(type => type.GetMembers(flags))
			.Where(member => member is PropertyInfo or FieldInfo);
		foreach (var member in members)
		{
			foreach (var attribute in attributes)
			{
				Assert.False(Attribute.IsDefined(member, attribute, inherit: true),
					$"Restore the convention for {attribute.Name} on {member.DeclaringType}.{member.Name}.");
			}
		}
	}

	[Fact]
	public void Explicit_mappings_preserve_complex_properties_and_owned_json()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql().Options);
		var employee = db.Model.FindEntityType(typeof(Employee))!;
		Assert.NotNull(employee.FindComplexProperty(nameof(Employee.BankDetails)));

		var application = db.Model.FindEntityType(typeof(EmployeeApplication))!;
		var personalInfo = application.FindNavigation(nameof(EmployeeApplication.PersonalInfo))!.TargetEntityType;
		Assert.True(personalInfo.IsOwned());
		Assert.Equal(nameof(EmployeeApplication.PersonalInfo), personalInfo.GetContainerColumnName());
		Assert.NotEmpty(application.GetDeclaredQueryFilters());
	}

	[Fact]
	public void Entity_sets_are_read_only_and_reuse_the_context_cache()
	{
		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql().Options);
		var sets = typeof(ShikshaMitraDbContext)
			.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
			.Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>));

		// A setter makes EF initialize the set on every new context, even when it is unused.
		foreach (var property in sets)
		{
			Assert.False(property.CanWrite, property.Name);
			var set = property.GetValue(db);
			Assert.NotNull(set);
			Assert.Same(set, property.GetValue(db));
		}
		Assert.Same(db.Set<HrReportRun>(), db.HrReportRuns);
	}

	[Fact]
	public void Extra_properties_remain_converted_and_school_filters_survive_model_discovery()
	{
		ShikshaMitraEfCoreEntityExtensionMappings.Configure();
		using var db = new ShikshaMitraDbContext(new DbContextOptionsBuilder<ShikshaMitraDbContext>()
			.UseNpgsql().Options);

		var model = db.Model;
		Assert.Null(model.FindEntityType(typeof(ExtraPropertyDictionary)));
		var run = model.FindEntityType(typeof(HrReportRun))!;
		var extra = run.FindProperty(nameof(HrReportRun.ExtraProperties))!;
		var converter = extra.GetTypeMapping().Converter!;
		var metadata = new ExtraPropertyDictionary { ["excelBlockLengthV1"] = 615063L };
		var restored = Assert.IsType<ExtraPropertyDictionary>(converter.ConvertFromProvider(converter.ConvertToProvider(metadata)));
		Assert.Equal("615063", restored["excelBlockLengthV1"]?.ToString());

		// These sets are private. Exercise the real context so discovery includes them.
		Type[] types = [typeof(EmployeeAttendance), typeof(StaffAttendanceDayLock), typeof(AutomatedNotificationsSettings),
			typeof(DocumentSetting), typeof(PayElement), typeof(ProfessionalTax), typeof(ProvidentFund)];
		foreach (var type in types)
		{
			var entity = model.FindEntityType(type)!;
			Assert.NotEmpty(entity.GetDeclaredQueryFilters());
			Assert.Equal(ValueGenerated.Never, entity.FindProperty("Id")!.ValueGenerated);
		}
	}
}