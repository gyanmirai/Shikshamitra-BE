using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Communication;

public sealed class CommunicationEmailDelivery(IRepository<ChannelProviderSetting, Guid> providers,
	IRepository<ConsentRecord, Guid> consents, IDataFilter filters, ICurrentTenant tenant,
	IAsyncQueryableExecuter queries) : ITransientDependency
{
	internal const string Smtp = "SMTP";

	internal static string Address(string? value)
	{
		var email = value?.Trim();
		return email is { Length: <= 256 } && MailAddress.TryCreate(email, out var address) &&
			string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase) ? email : string.Empty;
	}

	internal async Task<ChannelProviderSetting?> FindProviderAsync()
	{
		if (tenant.Id is not { } tenantId) return null;
		using var includeRemoved = filters.Disable<ISoftDelete>();
		var rows = (await providers.GetQueryableAsync()).Where(row =>
			row.TenantId == tenantId && row.Channel == CommunicationChannelType.Email);
		var provider = await queries.FirstOrDefaultAsync(rows.Where(row => !row.IsDeleted && row.IsEnabled &&
			row.Status == CommunicationProviderStatus.Enabled)
			.OrderByDescending(row => row.IsDefault).ThenByDescending(row => row.CreationTime).ThenBy(row => row.Id));
		if (provider != null || await queries.AnyAsync(rows)) return provider;

		// Use the same tenant SMTP sender as Student Onboarding for schools without a separate provider.
		return new ChannelProviderSetting(Guid.Empty, tenantId)
		{
			Channel = CommunicationChannelType.Email, ProviderName = Smtp, IsEnabled = true,
			Status = CommunicationProviderStatus.Enabled, ConsentRequired = false
		};
	}

	internal async Task<ILookup<string, Guid?>> ReadConsentAsync(IEnumerable<string> addresses)
	{
		var keys = addresses.Where(address => address.Length > 0).Distinct().ToArray();
		if (keys.Length == 0) return Array.Empty<(string Address, Guid? Id)>().ToLookup(row => row.Address, row => row.Id);
		var tenantId = tenant.Id;
		var records = await queries.ToListAsync((await consents.GetQueryableAsync()).Where(row =>
			row.TenantId == tenantId && row.Channel == CommunicationChannelType.Email &&
			row.Status == CommunicationConsentStatus.OptedIn && Enumerable.Contains(keys, row.Destination))
			.Select(row => new { row.Destination, row.RecipientId }));
		return records.ToLookup(row => row.Destination, row => row.RecipientId);
	}
}
