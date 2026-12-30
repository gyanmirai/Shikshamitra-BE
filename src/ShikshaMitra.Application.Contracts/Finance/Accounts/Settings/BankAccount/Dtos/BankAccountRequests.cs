using System;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Finance.Accounts.Settings.Dtos;

public class CreateBankAccountRequest
{
	// Optional for legacy clients. New bank accounts receive a server-generated internal code.
	public string? Code { get; set; }
	[System.Text.Json.Serialization.JsonIgnore]
	public Guid? AccountHeadId { get; set; }
	[Required]
	[StringLength(AccountSettingConsts.MaxBankNameLength)]
	public string BankName { get; set; } = string.Empty;
	[Required]
	[StringLength(AccountSettingConsts.MaxBankNameLength)]
	public string BranchName { get; set; } = string.Empty;
	public string? BranchAddress { get; set; }
	[Required]
	[StringLength(AccountSettingConsts.MaxBankNameLength)]
	public string AccountHolderName { get; set; } = string.Empty;
	public BankAccountType AccountType { get; set; }
	[Required]
	[DisableAuditing]
	public string AccountNumber { get; set; } = string.Empty;
	[StringLength(AccountSettingConsts.MaxBankPurposeLength)]
	public string? Purpose { get; set; }
	[Required]
	[DisableAuditing]
	public string IfscCode { get; set; } = string.Empty;
	[DisableAuditing]
	public string? UpiId { get; set; }
	public DateTimeOffset? EffectiveFrom { get; set; }
	public DateTimeOffset? EffectiveTo { get; set; }
	public decimal? OpeningBalance { get; set; }
	public string? ConcurrencyStamp { get; set; }
	[DisableAuditing]
	public BankAccountDocumentUpload? Document { get; set; }
}

public class UpdateBankAccountRequest : CreateBankAccountRequest
{
	// An omitted document leaves the existing attachment intact.
	public bool RemoveDocument { get; set; }
	public bool UpdateExistingUses { get; set; }
	public int? ExpectedExistingUseCount { get; set; }
	public string? ExistingUsesToken { get; set; }
	[StringLength(500)]
	public string? ExistingUsesChangeReason { get; set; }
}

public class SetDefaultBankAccountRequest
{
	[Required]
	public string ConcurrencyStamp { get; set; } = string.Empty;
}
