using System;
using System.Linq;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.HR.Employees.Settings;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Reports;
using Volo.Abp.Data;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore;

public class StartupModel_Tests
{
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
