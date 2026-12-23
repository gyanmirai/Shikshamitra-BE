using System;
using System.Linq;
using System.Text.Json;
using ShikshaMitra.Employees;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.HR.Employees;

internal static class ProtectedStaffFixture
{
	// The PostgreSQL population tests insert clones in one SQL statement, bypassing EF conversion and save events.
	public static string Identifiers(ICurrentTenant current, Guid school, int count, int batch)
	{
		using var tenant = current.Change(school);
		var pan = EmployeeFieldProtection.Text("Employee.PanNo").ConvertToProvider;
		var adhar = EmployeeFieldProtection.Text("Employee.AdharNo").ConvertToProvider;
		return JsonSerializer.Serialize(Enumerable.Range(1, count).Select(n =>
		{
			var syntheticPan = $"TEST{batch + n:D6}";
			var syntheticAdhar = $"999{batch + n:D9}";
			return new
			{
				PanNo = pan(syntheticPan),
				AdharNo = adhar(syntheticAdhar),
				PanLookup = EmployeeFieldProtection.PanLookup(school, syntheticPan),
				AdharLookup = EmployeeFieldProtection.AdharLookup(school, syntheticAdhar)
			};
		}));
	}
}
