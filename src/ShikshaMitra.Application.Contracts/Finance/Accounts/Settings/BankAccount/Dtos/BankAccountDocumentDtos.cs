using System.ComponentModel.DataAnnotations;
using Volo.Abp.Auditing;
using Volo.Abp.Validation;

namespace ShikshaMitra.Finance.Accounts.Settings.Dtos;

[DisableAuditing]
public class BankAccountDocumentUpload
{
	[Required, StringLength(255)]
	public string FileName { get; set; } = string.Empty;
	// The application service checks the byte count and file signature as a single value.
	// Avoid recursively validating millions of individual bytes in ABP's object validator.
	[Required, MaxLength(5 * 1024 * 1024), DisableValidation]
	public byte[] Content { get; set; } = [];
}

public record BankAccountDocumentInfo(string FileName, string ContentType, long Size);
public record BankAccountDocumentResponse(BankAccountDocumentInfo? Document);
