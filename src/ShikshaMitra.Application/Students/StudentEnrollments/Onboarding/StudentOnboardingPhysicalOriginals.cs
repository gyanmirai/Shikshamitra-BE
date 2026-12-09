using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Students.StudentEnrollments.Admissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;

namespace ShikshaMitra.Students.StudentEnrollments.Onboarding;

internal sealed record PhysicalOriginalCheck(Guid CheckedBy, string? CheckedByName, DateTime CheckedAt);

public class StudentOnboardingPhysicalOriginals(
	IRepository<AdmissionDocumentEvidence, Guid> evidence, IAsyncQueryableExecuter queries) : ITransientDependency
{
	private const string ChecksProperty = "PhysicalOriginalChecks";

	internal static bool RequiresCheck(AdmissionDocumentRequirement requirement) =>
		requirement.RequirePhysicalOriginal || requirement.CollectionMode is "original" or "both";

	// Existing original/both policies still use evidence collection and review for readiness.
	internal static bool AllowsSeparateCheck(AdmissionDocumentRequirement requirement) =>
		requirement.RequirePhysicalOriginal && requirement.CollectionMode is not ("original" or "both");

	internal static bool CanTrack(StudentOnboardingCase item) => item.Status != StudentOnboardingStatus.Cancelled;

	internal static string Key(Guid stageId, string code) => $"{stageId:N}/{code}";

	internal static Dictionary<string, PhysicalOriginalCheck> Read(StudentOnboardingCase item) =>
		item.ExtraProperties.TryGetValue(ChecksProperty, out var stored) && stored is string json
			? JsonSerializer.Deserialize<Dictionary<string, PhysicalOriginalCheck>>(json) ?? new()
			: new();

	internal static void Save(StudentOnboardingCase item, Dictionary<string, PhysicalOriginalCheck> checks) =>
		item.ExtraProperties[ChecksProperty] = JsonSerializer.Serialize(checks);

	internal async Task<Dictionary<Guid, int>> GetPendingCountsAsync(List<StudentOnboardingCase> items)
	{
		var candidates = items.Where(CanTrack).Select(item => new
		{
			Item = item,
			Checks = Read(item),
			Keys = OnboardingRequirementSnapshotService.Read(item)
				.SelectMany(stage => stage.Policy.Requirements.Where(RequiresCheck)
					.Select(requirement => new { stage.StageId, requirement.Code }))
				.ToArray()
		}).Where(row => row.Keys.Length > 0).ToArray();
		if (candidates.Length == 0) return new();

		var applicationIds = candidates.Select(row => row.Item.ApplicationId).Distinct().ToArray();
		var query = await evidence.GetQueryableAsync();
		var previouslyChecked = await queries.ToListAsync(query
			.Where(row => Enumerable.Contains(applicationIds, row.ApplicationId) &&
				row.OriginalSeenBy.HasValue && row.OriginalSeenAt.HasValue)
			.Select(row => new { row.ApplicationId, row.StageInstanceId, row.RequirementCode })
			.Distinct());
		var checkedKeys = previouslyChecked.Select(
			row => (row.ApplicationId, row.StageInstanceId, row.RequirementCode)).ToHashSet();

		return candidates.ToDictionary(row => row.Item.Id, row => row.Keys.Count(requirement =>
			!row.Checks.ContainsKey(Key(requirement.StageId, requirement.Code)) &&
			!checkedKeys.Contains((row.Item.ApplicationId, requirement.StageId, requirement.Code))));
	}
}
