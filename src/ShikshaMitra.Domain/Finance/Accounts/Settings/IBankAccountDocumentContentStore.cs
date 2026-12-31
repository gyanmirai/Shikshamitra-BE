using System;
using System.Threading.Tasks;

namespace ShikshaMitra.Domain.Finance.Accounts.Settings;

/// <summary>Replaces or removes existing bank evidence without materializing the stored binary content.</summary>
public interface IBankAccountDocumentContentStore
{
	const string ContainerName = "finance-bank-account-documents";
	static string ContentKey(Guid bankAccountId) => bankAccountId.ToString("N");
	Task<bool> TryReplaceAsync(Guid bankAccountId, byte[] content);
	Task<bool> TryRemoveAsync(Guid bankAccountId);
}
