using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using ShikshaMitra.HR.Employees.FamilyInfo;
using ShikshaMitra.HR.Employees.WorkExperienceContracts;

namespace ShikshaMitra.HR.Employees;

public static class EmployeeTabVersion
{
	// Version the selected tab only. The creation wizard starts with a known empty tab.
	public static string For(Guid id, FamilyInfoResponse family) =>
		family is { FatherDetails: null, MotherDetails: null, SpouseDetails: null }
			? "\"empty\"" : Stamp(id, family);

	public static string For(Guid id, List<WorkExperienceContract> rows) =>
		rows.Count == 0 ? "\"empty\"" : Stamp(id, rows);

	private static string Stamp<T>(Guid id, T tab) =>
		$"\"{Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { id, tab })))}\"";
}
