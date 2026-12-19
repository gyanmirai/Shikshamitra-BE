using System;
using System.Threading.Tasks;
using ShikshaMitra.HR.Payroll.Settings;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class ProvidentFundAppService_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
    private readonly IProvidentFundAppService _providentFundAppService;

    public ProvidentFundAppService_Tests()
    {
        _providentFundAppService = GetRequiredService<IProvidentFundAppService>();
    }

    #region Create Tests

    [Fact]
    public async Task Should_Create_Provident_Fund_Rule()
    {
        var input = new CreateUpdateProvidentFundDto
        {
            Name = "Standard PF",
            Code = "STD_PF",
            EmployeePercentage = 12,
            EmployerPercentage = 12
        };

        var result = await _providentFundAppService.CreateAsync(input);

        result.ShouldNotBeNull();
        result.Id.ShouldNotBe(Guid.Empty);
        result.Name.ShouldBe("Standard PF");
        result.Code.ShouldBe("STD_PF");
        result.EmployeePercentage.ShouldBe(12);
        result.EmployerPercentage.ShouldBe(12);
    }

    [Fact]
    public async Task Should_Not_Create_Duplicate_PF_Code()
    {
        const string code = "PF_DUPLICATE";
        await _providentFundAppService.CreateAsync(new CreateUpdateProvidentFundDto
        {
            Name = "First PF Rule",
            Code = code,
            EmployeePercentage = 10,
            EmployerPercentage = 10
        });

        var exception = await Should.ThrowAsync<BusinessException>(async () =>
        {
            await _providentFundAppService.CreateAsync(new CreateUpdateProvidentFundDto
            {
                Name = "Second PF Rule",
                Code = code,
                EmployeePercentage = 12,
                EmployerPercentage = 12
            });
        });

        exception.Code.ShouldBe("ShikshaMitra:ProvidentFundCodeAlreadyExists");
    }

    [Fact]
    public async Task Should_Create_With_Different_Percentages()
    {
        var input = new CreateUpdateProvidentFundDto
        {
            Name = "Enhanced PF",
            Code = "ENH_PF",
            EmployeePercentage = 12,
            EmployerPercentage = 15
        };

        var result = await _providentFundAppService.CreateAsync(input);

        result.EmployeePercentage.ShouldBe(12);
        result.EmployerPercentage.ShouldBe(15);
    }

    [Fact]
    public async Task Should_Create_With_Zero_Percentages()
    {
        var input = new CreateUpdateProvidentFundDto
        {
            Name = "No Contribution PF",
            Code = "ZERO_PF",
            EmployeePercentage = 0,
            EmployerPercentage = 0
        };

        var result = await _providentFundAppService.CreateAsync(input);

        result.EmployeePercentage.ShouldBe(0);
        result.EmployerPercentage.ShouldBe(0);
    }

    #endregion

    #region Get Tests

    [Fact]
    public async Task Should_Get_Provident_Fund_By_Id()
    {
        var created = await CreateTestProvidentFundAsync("Get By ID PF", "GET_PF");

        var result = await _providentFundAppService.GetAsync(created.Id);

        result.ShouldNotBeNull();
        result.Id.ShouldBe(created.Id);
        result.Name.ShouldBe("Get By ID PF");
        result.Code.ShouldBe("GET_PF");
    }

    [Fact]
    public async Task Should_Throw_When_PF_Not_Found()
    {
        await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(async () =>
        {
            await _providentFundAppService.GetAsync(Guid.NewGuid());
        });
    }

    [Fact]
    public async Task Should_Get_Paginated_List()
    {
        var suffixes = new[] { "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O" };
        for (int i = 0; i < 15; i++)
        {
            await CreateTestProvidentFundAsync($"Paginated PF {i + 1}", $"PG_PF_{suffixes[i]}");
        }

        var input = new PagedAndSortedResultRequestDto
        {
            SkipCount = 0,
            MaxResultCount = 10
        };

        var result = await _providentFundAppService.GetListAsync(input);

        result.ShouldNotBeNull();
        result.Items.Count.ShouldBeLessThanOrEqualTo(10);
        result.TotalCount.ShouldBeGreaterThanOrEqualTo(15);
    }

    [Fact]
    public async Task Should_Search_By_Name()
    {
        await CreateTestProvidentFundAsync("Searchable PF Rule", "SEARCH_PF");
        await CreateTestProvidentFundAsync("Other Rule", "OTHER_PF");

        var result = await _providentFundAppService.GetFilteredListAsync(0, 50, "Searchable");

        result.Items.ShouldContain(x => x.Name.Contains("Searchable"));
        result.Items.ShouldNotContain(x => x.Name == "Other Rule");
    }

    [Fact]
    public async Task Should_Search_By_Code()
    {
        await CreateTestProvidentFundAsync("PF By Code", "UNIQUE_CODE");
        await CreateTestProvidentFundAsync("Another PF", "DIFF_CODE");

        var result = await _providentFundAppService.GetFilteredListAsync(0, 50, "UNIQUE");

        result.Items.ShouldContain(x => x.Code == "UNIQUE_CODE");
    }

    [Fact]
    public async Task Should_Return_All_When_Search_Is_Null()
    {
        await CreateTestProvidentFundAsync("Null Search PF A", "NS_PF_A");
        await CreateTestProvidentFundAsync("Null Search PF B", "NS_PF_B");

        var result = await _providentFundAppService.GetFilteredListAsync(0, 100, null);

        result.Items.Count.ShouldBeGreaterThanOrEqualTo(2);
    }

    #endregion

    #region Update Tests

    [Fact]
    public async Task Should_Update_Provident_Fund()
    {
        var created = await CreateTestProvidentFundAsync("Original PF", "ORIG_PF");

        var updateInput = new CreateUpdateProvidentFundDto
        {
            Name = "Updated PF",
            Code = "UPD_PF",
            EmployeePercentage = 15,
            EmployerPercentage = 18
        };

        var result = await _providentFundAppService.UpdateAsync(created.Id, updateInput);

        result.ShouldNotBeNull();
        result.Name.ShouldBe("Updated PF");
        result.Code.ShouldBe("UPD_PF");
        result.EmployeePercentage.ShouldBe(15);
        result.EmployerPercentage.ShouldBe(18);
        result.Version.ShouldBe(created.Version + 1);
    }

    #endregion

    #region Delete Tests

    [Fact]
    public async Task Should_Delete_Provident_Fund()
    {
        var created = await CreateTestProvidentFundAsync("PF to Delete", "DEL_PF");

        await _providentFundAppService.DeleteAsync(created.Id);

        await Should.ThrowAsync<Volo.Abp.Domain.Entities.EntityNotFoundException>(async () =>
        {
            await _providentFundAppService.GetAsync(created.Id);
        });
    }

    #endregion

    #region Edge Cases

    [Fact]
    public async Task Should_Not_Create_Duplicate_PF_Name()
    {
        const string name = "Duplicate Name PF";
        await _providentFundAppService.CreateAsync(new CreateUpdateProvidentFundDto
        {
            Name = name,
            Code = "DUP_NAME_A",
            EmployeePercentage = 12,
            EmployerPercentage = 12
        });

        var exception = await Should.ThrowAsync<BusinessException>(async () =>
        {
            await _providentFundAppService.CreateAsync(new CreateUpdateProvidentFundDto
            {
                Name = name,
                Code = "DUP_NAME_B",
                EmployeePercentage = 10,
                EmployerPercentage = 10
            });
        });

        exception.Code.ShouldBe("ShikshaMitra:ProvidentFundNameAlreadyExists");
    }

    [Fact]
    public async Task Should_Not_Create_Duplicate_PF_Name_Case_Insensitive()
    {
        await _providentFundAppService.CreateAsync(new CreateUpdateProvidentFundDto
        {
            Name = "Basic PF Rule",
            Code = "CASE_INS_A",
            EmployeePercentage = 12,
            EmployerPercentage = 12
        });

        var exception = await Should.ThrowAsync<BusinessException>(async () =>
        {
            await _providentFundAppService.CreateAsync(new CreateUpdateProvidentFundDto
            {
                Name = "basic pf rule",
                Code = "CASE_INS_B",
                EmployeePercentage = 12,
                EmployerPercentage = 12
            });
        });

        exception.Code.ShouldBe("ShikshaMitra:ProvidentFundNameAlreadyExists");
    }

    [Fact]
    public async Task Should_Not_Update_To_Duplicate_Name()
    {
        await CreateTestProvidentFundAsync("Existing PF Name", "EXIST_NM");
        var second = await CreateTestProvidentFundAsync("Second PF Name", "SECOND_NM");

        var exception = await Should.ThrowAsync<BusinessException>(async () =>
        {
            await _providentFundAppService.UpdateAsync(second.Id, new CreateUpdateProvidentFundDto
            {
                Name = "Existing PF Name",
                Code = "SECOND_NM",
                EmployeePercentage = 12,
                EmployerPercentage = 12
            });
        });

        exception.Code.ShouldBe("ShikshaMitra:ProvidentFundNameAlreadyExists");
    }

    [Fact]
    public async Task Should_Allow_Update_With_Same_Name()
    {
        var created = await CreateTestProvidentFundAsync("Same Name PF", "SAME_NM");

        var result = await _providentFundAppService.UpdateAsync(created.Id, new CreateUpdateProvidentFundDto
        {
            Name = "Same Name PF",
            Code = "SAME_NM",
            EmployeePercentage = 15,
            EmployerPercentage = 15
        });

        result.Name.ShouldBe("Same Name PF");
        result.EmployeePercentage.ShouldBe(15);
    }

    [Fact]
    public async Task Should_Allow_Reuse_Name_After_Delete()
    {
        var created = await CreateTestProvidentFundAsync("Reusable PF Name", "REUSE_NM");
        await _providentFundAppService.DeleteAsync(created.Id);

        var recreated = await _providentFundAppService.CreateAsync(new CreateUpdateProvidentFundDto
        {
            Name = "Reusable PF Name",
            Code = "REUSE_NM_B",
            EmployeePercentage = 12,
            EmployerPercentage = 12
        });

        recreated.ShouldNotBeNull();
        recreated.Name.ShouldBe("Reusable PF Name");
    }

    [Fact]
    public async Task Should_Handle_Special_Characters_In_Name()
    {
        var input = new CreateUpdateProvidentFundDto
        {
            Name = "PF Rule & Contribution (12%) - Standard",
            Code = "SPEC_PF",
            EmployeePercentage = 12,
            EmployerPercentage = 12
        };

        var result = await _providentFundAppService.CreateAsync(input);

        result.Name.ShouldBe(input.Name);
    }

    [Fact]
    public async Task Should_Handle_Decimal_Percentages()
    {
        var input = new CreateUpdateProvidentFundDto
        {
            Name = "Fractional PF",
            Code = "FRAC_PF",
            EmployeePercentage = 12.5m,
            EmployerPercentage = 13.67m
        };

        var result = await _providentFundAppService.CreateAsync(input);

        result.EmployeePercentage.ShouldBe(12.5m);
        result.EmployerPercentage.ShouldBe(13.67m);
    }

    #endregion

    #region Helper Methods

    private async Task<ProvidentFundDto> CreateTestProvidentFundAsync(
        string name,
        string code,
        decimal employeePercentage = 12,
        decimal employerPercentage = 12)
    {
        var input = new CreateUpdateProvidentFundDto
        {
            Name = name,
            Code = code,
            EmployeePercentage = employeePercentage,
            EmployerPercentage = employerPercentage
        };

        return await _providentFundAppService.CreateAsync(input);
    }

    #endregion
}
