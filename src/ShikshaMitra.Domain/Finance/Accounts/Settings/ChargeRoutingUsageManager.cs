using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Fees.Charges;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace ShikshaMitra.Domain.Finance.Accounts.Settings;

/// <summary>Protects routing for pending and outstanding charges while allowing historical masters to retire.</summary>
public class ChargeRoutingUsageManager(
    IRepository<ChargeRequest, Guid> requests,
    IRepository<Charge, Guid> charges,
    IRepository<ChargeCollectionRecord, Guid> collections,
    IRepository<FeeRecordMetadata, Guid> receipts,
    IRepository<ChargeWaiverApplication, Guid> waivers) : DomainService
{
    public async Task<bool> HasOpenChargesAsync(Guid? categoryId = null, Guid? chargeCategoryId = null) =>
        (await GetOpenIncomeCategoryIdsAsync(categoryId.HasValue ? [categoryId.Value] : null, chargeCategoryId)).Count > 0;

    public async Task<HashSet<Guid?>> GetOpenIncomeCategoryIdsAsync(Guid[]? categoryIds, Guid? chargeCategoryId = null)
    {
        var requestQuery = await requests.GetQueryableAsync();
        var chargeQuery = await charges.GetQueryableAsync();
        if (categoryIds != null)
            requestQuery = requestQuery.Where(request => request.IncomeCategoryId.HasValue &&
                Enumerable.Contains(categoryIds, request.IncomeCategoryId.Value));
        var linked = await AsyncExecuter.ToListAsync(
            from request in requestQuery
            join charge in chargeQuery on request.Id equals charge.ChargeRequestId
            where (!chargeCategoryId.HasValue || request.ChargeCategoryId == chargeCategoryId || charge.ChargeCategoryId == chargeCategoryId) &&
                  (charge.Status == ChargeStatus.Pending || charge.Status == ChargeStatus.Approved)
            select new { charge.Id, charge.Amount, charge.Status, request.IncomeCategoryId });
        var open = linked.Where(x => x.Status == ChargeStatus.Pending).Select(x => x.IncomeCategoryId).ToHashSet();
        var ids = linked.Where(x => x.Status == ChargeStatus.Approved && !open.Contains(x.IncomeCategoryId)).Select(x => x.Id).ToArray();
        if (ids.Length == 0) return open;
        var collectionQuery = await collections.GetQueryableAsync();
        var receiptQuery = await receipts.GetQueryableAsync();
        var paid = await AsyncExecuter.ToListAsync(
            from payment in collectionQuery
            join receipt in receiptQuery on payment.FeeRecordMetadataId equals receipt.Id
            where Enumerable.Contains(ids, payment.ChargeId) && receipt.Status != FeeCollectionStatus.Reversed
            select new { payment.ChargeId, payment.Amount });
        var waived = await waivers.GetListAsync(x => Enumerable.Contains(ids, x.ChargeId));
        var paidByCharge = paid.ToLookup(x => x.ChargeId);
        var waivedByCharge = waived.ToLookup(x => x.ChargeId);
        open.UnionWith(linked.Where(charge => charge.Status == ChargeStatus.Approved && charge.Amount >
            paidByCharge[charge.Id].Sum(x => Math.Round((decimal)x.Amount, 2)) +
            waivedByCharge[charge.Id].Sum(x => x.EffectiveAmount)).Select(charge => charge.IncomeCategoryId));
        return open;
    }
}
