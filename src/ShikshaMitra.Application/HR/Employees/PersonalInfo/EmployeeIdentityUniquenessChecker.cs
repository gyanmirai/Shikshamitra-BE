using System;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.Employees.PersonalInfo;

public class EmployeeIdentityUniquenessChecker(EmployeeIdentifierUniquenessService identifiers) : ITransientDependency
{
	public Task EnsurePanAndAdharAreUniqueAsync(string? panNo, string? adharNo, Guid? currentEmployeeId = null) =>
		identifiers.EnsurePanAndAdharAreUniqueAsync(panNo, adharNo, currentEmployeeId);

	public static string? NormalizePan(string? panNo) => EmployeeIdentifierNormalizer.NormalizePan(panNo);
}
