using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Fees.Settings;
using ShikshaMitra.Finance.Reports;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Shouldly;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Linq;
using Xunit;

namespace ShikshaMitra.Finance;

public class FinanceReportOptions_Tests
{
    [Fact]
    public async Task Options_read_hierarchy_once_and_keep_division_scope_and_empty_year_access()
    {
        var tenantId = Guid.NewGuid();
        var divisionYear = Year("Division year");
        var fullYear = Year("Full year without classes");
        var hiddenYear = Year("Hidden year");
        var board = new EducationBoard(Guid.NewGuid(), tenantId, EducationBoardType.CBSE, divisionYear.Id);
        var medium = new EducationMedium(Guid.NewGuid(), tenantId, "English", board.Id);
        var stage = new EducationMediumStage(Guid.NewGuid(), tenantId, "Primary", null, medium.Id);
        var standard = new Standard(Guid.NewGuid(), tenantId, "Class 1", 1, stage.Id, null);
        var shown = new Division(Guid.NewGuid(), tenantId, "A", standard.Id, 30, "A1");
        var hidden = new Division(Guid.NewGuid(), tenantId, "B", standard.Id, 30, "B1");
        var years = Repository(divisionYear, fullYear, hiddenYear);
        var boards = Repository(board);
        var divisions = Repository(shown, hidden);
        var scopes = Substitute.For<IFinanceAcademicScopeAccessService>();
        scopes.GetCurrentUserScopeAsync().Returns(new UserScopeContext
        {
            TenantId = tenantId,
            AcademicYearIds = [divisionYear.Id, fullYear.Id],
            WildcardBoardAcademicYearIds = [fullYear.Id],
            DivisionIds = [shown.Id]
        });
        var permissions = Substitute.For<IPermissionChecker>();
        permissions.IsGrantedAsync(Arg.Any<string[]>()).Returns(call =>
        {
            var grants = new MultiplePermissionGrantResult();
            foreach (var permission in call.Arg<string[]>())
                grants.Result[permission] = permission == ShikshaMitraSubmodulePermissions.Finance.Fees_InvoiceReceipt.View
                    ? PermissionGrantResult.Granted : PermissionGrantResult.Prohibited;
            return Task.FromResult(grants);
        });
        var queries = new AsyncQueryableExecuter([]);
        var scopeService = new FinanceReportScopeService(new(), scopes, years, boards, Repository(medium),
            Repository(stage), Repository(standard), divisions, Substitute.For<ICurrentTenant>(), permissions, queries);
        var service = new FinanceReportAppService(new([], null!, null!), scopeService, null!, null!, null!,
            Repository<FeeHead>(), Repository<ReceiptBook>(), null!, queries);

        var options = await service.GetOptionsAsync();

        options.AcademicYears.Select(option => option.Id).ShouldBe([divisionYear.Id.ToString(), fullYear.Id.ToString()]);
        options.AcademicYears.Select(option => option.YearWideOnly).ShouldBe([false, true]);
        options.Scope.ShouldHaveSingleItem().Divisions.ShouldHaveSingleItem().Id.ShouldBe(shown.Id.ToString());
        options.ReportTypes.Select(option => option.Id).ShouldBe([FinanceReportTypes.FeeDemandSummary, FinanceReportTypes.ReceiptRegister]);
        options.ReportTypes.Select(option => option.YearWideOnly).ShouldBe([true, false]);
        await scopes.Received(1).GetCurrentUserScopeAsync();
        await years.Received(1).GetListAsync();
        await boards.Received(1).GetQueryableAsync();
        await boards.DidNotReceive().GetListAsync();
        await divisions.Received(1).GetQueryableAsync();
        await divisions.DidNotReceive().GetListAsync();

        AcademicYear Year(string name) => new(Guid.NewGuid(), tenantId, name,
            new DateTime(2026, 4, 1), new DateTime(2027, 3, 31));
    }

    private static IRepository<TEntity, Guid> Repository<TEntity>(params TEntity[] rows)
        where TEntity : class, IEntity<Guid>
    {
        var repository = Substitute.For<IRepository<TEntity, Guid>>();
        repository.GetListAsync().Returns(Task.FromResult(rows.ToList()));
        repository.GetQueryableAsync().Returns(Task.FromResult(rows.AsQueryable()));
        return repository;
    }
}
