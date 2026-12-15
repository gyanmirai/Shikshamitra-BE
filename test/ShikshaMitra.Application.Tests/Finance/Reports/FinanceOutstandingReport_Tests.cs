using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Fees.Collections;
using ShikshaMitra.Finance.Fees.FeeCollection;
using ShikshaMitra.Finance.Reports;
using ShikshaMitra.Students;
using ShikshaMitra.Students.StudentEnrollments;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.SchoolIdentity;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Linq;
using Xunit;

namespace ShikshaMitra.Finance;

public class FinanceOutstandingReport_Tests
{
    [Fact]
    public async Task Preview_and_pdf_reconcile_to_the_full_filtered_due_population()
    {
        var tenant = Guid.NewGuid();
        var year = Guid.NewGuid();
        var board = Guid.NewGuid();
        var medium = Guid.NewGuid();
        var stage = Guid.NewGuid();
        var standard = new Standard(Guid.NewGuid(), tenant, "Class 1", 1, stage, null);
        var first = new Division(Guid.NewGuid(), tenant, "A", standard.Id, 30, "A");
        var second = new Division(Guid.NewGuid(), tenant, "B", standard.Id, 30, "B");
        var firstPayer = Payer(first.Id, "An intentionally long applicant name to verify wrapping in the payer column");
        var secondPayer = Payer(second.Id, "Second applicant");
        var head = new FeeHead(Guid.NewGuid(), tenant, year, Guid.NewGuid(),
            "A long fee head for the science, laboratory, and technology program", null, true, null, Guid.NewGuid());
        var unpaid = Enumerable.Range(0, 86).Select(_ => Due(firstPayer.Id, "June installment")).ToList();
        var partial = Due(secondPayer.Id, "June installment");
        partial.ApplyPayment(10.15m);
        partial.ApplyAdjustmentCredit(5.10m);
        var paid = Due(firstPayer.Id, "June installment");
        paid.ApplyPayment(paid.OriginalAmount);
        var dueRepository = Substitute.For<IDueFeeRepository>();
        dueRepository.GetQueryableAsync().Returns(unpaid.Append(partial).Append(paid)
            .Append(Due(secondPayer.Id, "September installment")).AsQueryable());
        var queries = new AsyncQueryableExecuter([]);
        var standards = Repository(standard);
        var divisions = Repository(first, second);
        var payers = new FinanceReportPayerQueryService(Repository<Student>(), Repository(firstPayer, secondPayer), queries,
            Repository<StudentEnrollment>(), standards, Repository<EducationMediumStage>(),
            Repository<EducationMedium>(), Repository<EducationBoard>());
        var generator = new FinanceReportGenerator([], new(dueRepository, Repository(head), standards, divisions,
            Repository<FeeCollectionDueFeeAllocation>(), Repository<FeeRecordMetadata>(), payers, queries), null!);
        var scope = new FinanceReportExecutionScope
        {
            TenantId = tenant,
            UserScope = new() { IsAdmin = true },
            OutstandingReport = new("2026–2027",
                [new(year, "2026–2027", board, "CBSE", medium, "English", stage, "Primary", standard.Id,
                    standard.Name, [new(first.Id, first.Name), new(second.Id, second.Name)])], board, medium, stage)
        };
        var request = new FinanceReportRequestDto
        {
            ReportType = FinanceReportTypes.OutstandingFees,
            Format = "pdf",
            Page = 2,
            PageSize = 25,
            Filters = new() { AcademicYearIds = [year], GroupBy = "organizationClassDivision", Installment = "June" }
        };
        new FinanceReportRequestGuard().ValidateAndNormalize(request);

        var preview = await generator.GenerateAsync(request, scope, exportAllRows: false);
        var export = await generator.GenerateAsync(request, scope, exportAllRows: true);
        var matched = unpaid.Append(partial).ToList();
        var expected = new FinanceOutstandingTotalsDto(matched.Sum(due => due.NetPayableAmount),
            matched.Sum(due => due.AppliedPaymentAmount), matched.Sum(due => due.OutstandingAmount));
        preview.TotalCount.ShouldBe(matched.Count);
        export.Rows.Count.ShouldBe(matched.Count);
        preview.Rows.Select(row => row["Outstanding"]).ShouldBe(export.Rows.Skip(25).Take(25).Select(row => row["Outstanding"]));
        preview.Outstanding!.Totals.ShouldBe(expected);
        export.Outstanding!.Totals.ShouldBe(expected);
        preview.Outstanding.AppliedFilters.ShouldBe(["Installment contains: June"]);
        var organization = export.Outstanding.Groups.ShouldHaveSingleItem();
        organization.Label.ShouldBe("Organization: Primary");
        var byDivision = organization.Children.ShouldHaveSingleItem().Children;
        byDivision.Select(group => group.Label).ShouldBe(["Division: A", "Division: B"]);
        byDivision[0].Totals.Outstanding.ShouldBe(unpaid.Sum(due => due.OutstandingAmount));
        byDivision[1].Totals.Outstanding.ShouldBe(partial.OutstandingAmount);
        preview.Outstanding.Groups.Single().Children.Single().Children.ShouldHaveSingleItem().RowCount.ShouldBe(86);

        var branding = new FinanceReportBranding(new SchoolBrandingDto
        {
            SchoolName = "Sample Institute",
            AddressLines = ["School Road", "Surat, Gujarat 395001"],
            SchoolPhone = "+91 00000 00000",
            SchoolEmail = "office@example.test"
        }, null);
        await Render("grouped", export);
        request.Filters.GroupBy = null;
        var flat = await generator.GenerateAsync(request, scope, exportAllRows: true);
        flat.Outstanding!.Groups.ShouldBeEmpty();
        flat.Outstanding.Totals.ShouldBe(expected);
        await Render("flat", flat);
        request.Filters.Installment = "Nothing matches";
        var empty = await generator.GenerateAsync(request, scope, exportAllRows: true);
        empty.Rows.ShouldBeEmpty();
        empty.Outstanding!.Totals.Outstanding.ShouldBe(0m);
        await Render("empty", empty);

        FinanceFeeAccount Payer(Guid division, string name)
        {
            var account = new FinanceFeeAccount(Guid.NewGuid(), tenant, Guid.NewGuid(), Guid.NewGuid(), year,
                board, medium, stage, standard.Id, name);
            account.SetDivision(division);
            return account;
        }

        DueFee Due(Guid account, string installment) =>
            new(Guid.NewGuid(), tenant, null, head.Id, MonthEnum.June, 2026, false, 120.25m,
                new DateTime(2026, 6, 1), installmentName: installment, financeFeeAccountId: account);

        async Task Render(string name, FinanceReportPreviewDto data)
        {
            var pdf = await new FinancePdfService().GenerateReportPdfAsync(data, branding);
            Encoding.ASCII.GetString(pdf, 0, 5).ShouldBe("%PDF-");
            var output = Environment.GetEnvironmentVariable("FINANCE_REPORT_VERIFY_ARTIFACTS");
            if (!string.IsNullOrWhiteSpace(output))
            {
                Directory.CreateDirectory(output);
                await File.WriteAllBytesAsync(Path.Combine(output, $"outstanding-{name}.pdf"), pdf);
            }
        }
    }

    private static IRepository<TEntity, Guid> Repository<TEntity>(params TEntity[] rows)
        where TEntity : class, IEntity<Guid>
    {
        var repository = Substitute.For<IRepository<TEntity, Guid>>();
        repository.GetQueryableAsync().Returns(rows.AsQueryable());
        return repository;
    }
}
