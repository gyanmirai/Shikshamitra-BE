namespace ShikshaMitra.Domain.Finance.Policies;

public class FinancePolicyVersionImpactDto
{
	public int CurrentVersion { get; set; }
	public int DraftFeeStructureCount { get; set; }
	public int PublishedFeeStructureCount { get; set; }
	public int EligiblePublishedFeeStructureCount { get; set; }
	public int ProtectedDraftCount { get; set; }
	public bool CanUpdateDraftUses { get; set; }
	public bool CanUpdateExistingUses { get; set; }
}
