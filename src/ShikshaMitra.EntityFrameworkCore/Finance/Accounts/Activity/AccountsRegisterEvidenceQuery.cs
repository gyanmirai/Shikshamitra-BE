using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Accounts.Incomes;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;

namespace ShikshaMitra.Finance.Accounts.Activity;

public class AccountsRegisterEvidenceQuery(IDbContextProvider<ShikshaMitraDbContext> contexts)
    : IAccountsRegisterEvidenceQuery, ITransientDependency
{
    public async Task<IQueryable<AccountsTransactionParty>> PartiesAsync(Guid? tenantId, Guid academicYearId)
    {
        var db = await contexts.GetDbContextAsync();
        if (db.Database.IsNpgsql())
            return db.Database.SqlQuery<AccountsTransactionParty>($"""
                SELECT "Id", COALESCE("ExtraProperties"::jsonb ->> 'Counterparty', '') AS "Counterparty"
                FROM "Finance_Transactions"
                WHERE "TenantId" IS NOT DISTINCT FROM {tenantId} AND "AcademicYearId" = {academicYearId} AND NOT "IsDeleted"
                """);
        return db.Database.SqlQuery<AccountsTransactionParty>($"""
            SELECT "Id", COALESCE(json_extract("ExtraProperties", '$.Counterparty'), '') AS "Counterparty"
            FROM "Finance_Transactions"
            WHERE "TenantId" IS {tenantId} AND "AcademicYearId" = {academicYearId} AND NOT "IsDeleted"
            """);
    }

    public async Task<IQueryable<AccountsRefundEntryTime>?> RefundTimesAsync(Guid? tenantId, Guid academicYearId)
    {
        var db = await contexts.GetDbContextAsync();
        // Read the immutable refund instant using the transaction date SQL type, including
        // the runtime legacy timestamp mapping. SQLite retains its exact scalar fallback
        // rather than rounding stored instants.
        if (!db.Database.IsNpgsql()) return null;
        var dateType = db.Model.FindEntityType(typeof(Transaction))!.FindProperty(nameof(Transaction.PaymentDate))!.GetColumnType();
        var instant = dateType == "timestamp without time zone" ? "e.\"PostedAt\" AT TIME ZONE 'UTC'" : "e.\"PostedAt\"";
        var sql = FormattableStringFactory.Create("""
            SELECT e."Id", 
            """ + instant + """
             AS "PostedAtUtc"
            FROM "Finance_FeeRefundAccountingEntries" e
            JOIN "Finance_FeeRefundRequests" r ON r."Id" = e."RefundRequestId"
            WHERE e."TenantId" IS NOT DISTINCT FROM {0} AND r."TenantId" IS NOT DISTINCT FROM {0}
              AND r."AcademicYearId" = {1} AND NOT r."IsDeleted"
            """, tenantId, academicYearId);
        return db.Database.SqlQuery<AccountsRefundEntryTime>(sql);
    }

    public async Task<IQueryable<AccountsCashDepositIncome>> CashDepositIncomeAsync(Guid? tenantId, Guid academicYearId)
    {
        var db = await contexts.GetDbContextAsync();
        var postgres = db.Database.IsNpgsql();
        var jsonRows = postgres ? """jsonb_each(c."ExtraProperties"::jsonb)""" : """json_each(c."ExtraProperties")""";
        var evidenceDeposit = postgres ? """(j.value #>> ARRAY[]::text[])::jsonb ->> 'depositId'""" : """json_extract(j.value, '$.depositId')""";
        var evidenceBank = postgres ? """(j.value #>> ARRAY[]::text[])::jsonb ->> 'bankAccountId'""" : """json_extract(j.value, '$.bankAccountId')""";
        var incomeDeposit = postgres ? """t."ExtraProperties"::jsonb ->> 'CashDepositId'""" : """json_extract(t."ExtraProperties", '$.CashDepositId')""";
        var batchText = "substr(j.key,13,8) || '-' || substr(j.key,21,4) || '-' || substr(j.key,25,4) || '-' || substr(j.key,29,4) || '-' || substr(j.key,33,12)";
        var batchId = postgres ? $"({batchText})::uuid" : $"upper({batchText})";
        var dateType = db.Model.FindEntityType(typeof(Transaction))!.FindProperty(nameof(Transaction.PaymentDate))!.GetColumnType();
        var depositDate = postgres && dateType == "timestamp without time zone"
            ? """d."DepositDate" AT TIME ZONE 'UTC'""" : """d."DepositDate" """;
        var tenantEquals = postgres ? "IS NOT DISTINCT FROM" : "IS";
        var sql = FormattableStringFactory.Create($$"""
            SELECT mapped."TransactionId", mapped."BatchId", mapped."DepositId",
                   mapped."Reference", mapped."Payer", mapped."ReceiptReference", mapped."DepositDate"
            FROM (
                SELECT t."Id" AS "TransactionId", {{batchId}} AS "BatchId", d."Id" AS "DepositId",
                       'CD-' || upper(substr(j.key,13)) AS "Reference",
                       c."PayerName" AS "Payer", c."Reference" AS "ReceiptReference", {{depositDate}} AS "DepositDate",
                       count(*) OVER (PARTITION BY t."Id") AS match_count,
                       CASE WHEN {{incomeDeposit}} IS NULL AND c."IncomeTransactionId" IS NOT NULL AND
                           t."Id" <> c."IncomeTransactionId" THEN
                           count(*) OVER (PARTITION BY d."Id")
                       ELSE 1 END AS manual_match_count
                FROM "Finance_CashCollections" c
                JOIN "Finance_CashDeposits" d ON d."CashCollectionId"=c."Id"
                CROSS JOIN {{jsonRows}} j
                JOIN "Finance_Transactions" t ON t."CashCollectionId"=c."Id"
                WHERE c."TenantId" {{tenantEquals}} {0} AND c."AcademicYearId"={1} AND NOT c."IsDeleted"
                  AND t."TenantId" {{tenantEquals}} {0} AND t."AcademicYearId"={1} AND NOT t."IsDeleted"
                  AND t."TransactionType"=0 AND t."PaymentMethod"=0 AND t."IsConfirmed" AND cast(t."Amount" as numeric)>0
                  AND j.key LIKE 'BulkDeposit:%' AND length(j.key)=44
                  AND lower(CAST(d."Id" AS text))={{evidenceDeposit}}
                  AND lower(CAST(t."BankAccountId" AS text))={{evidenceBank}}
                  AND d."Amount"=d."CreditedAmount" AND cast(d."Amount" as numeric)>0
                  AND (
                    {{incomeDeposit}}=lower(CAST(d."Id" AS text))
                    OR ({{incomeDeposit}} IS NULL AND (
                      t."SourceKey" LIKE c."IncomeSourceKeyPrefix" || 'bank-share:' ||
                          replace(lower(CAST(d."Id" AS text)), '-', '') || ':%'
                      OR (c."ApprovedAt"=d."DepositDate" AND (
                          t."Id"=c."IncomeTransactionId" OR
                          (t."SourceKey" LIKE c."IncomeSourceKeyPrefix" || '%' AND t."SourceKey" NOT LIKE c."IncomeSourceKeyPrefix" || 'bank-share:%')
                      ))
                      OR (c."IncomeTransactionId" IS NOT NULL AND t."Id"<>c."IncomeTransactionId" AND
                          t."SourceKey" IS NULL AND t."Amount"=d."Amount")
                    ))
                  )
            ) mapped WHERE mapped.match_count=1 AND mapped.manual_match_count=1
            """, tenantId, academicYearId);
        return db.Database.SqlQuery<AccountsCashDepositIncome>(sql);
    }
}
