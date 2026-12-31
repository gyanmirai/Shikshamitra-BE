using System.ComponentModel.DataAnnotations;
using Volo.Abp.Auditing;

namespace ShikshaMitra.Finance.Accounts.Settings.Dtos;

[DisableAuditing]
public class BankAccountDocumentUpload
{
	[Required, StringLength(255)]
	public string FileName { get; set; } = string.Empty;
	[Required, MaxLength(5 * 1024 * 1024)]
	public byte[] Content { get; set; } = [];
}

public record BankAccountDocumentInfo(string FileName, string ContentType, long Size);
public record BankAccountDocumentResponse(BankAccountDocumentInfo? Document);
