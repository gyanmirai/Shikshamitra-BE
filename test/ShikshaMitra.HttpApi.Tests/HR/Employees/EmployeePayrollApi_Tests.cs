using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.AttendanceAndLeaves;
using ShikshaMitra.HR.AttendanceAndLeaves.Settings;
using ShikshaMitra.HR.Employees.Payroll;
using ShikshaMitra.HR.Payroll;
using ShikshaMitra.HR.Payroll.RunPayroll;
using ShikshaMitra.HR.Payroll.SalaryStructure;
using ShikshaMitra.HR.Payroll.Settings;
using ShikshaMitra.HR.Policies;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Infrastructure.Traits;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name)]
[TestModule(TestTraits.Modules.HR)]
public class EmployeePayrollApi_Tests : ShikshaMitraApiTestBase
{
	private const string BaseUrl = "/api/employees";

	public EmployeePayrollApi_Tests(ShikshaMitraApiTestFactory factory) : base(factory) { }

	[Fact]
	public async Task Pending_bank_setup_is_private_retryable_and_bound_to_one_decision()
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "BankReview");
		var url = $"{BaseUrl}/{id}/payroll";
		var patch = new EmployeePayrollProfileDetailsPatch { BankDetails = BuildPayrollContract().BankDetails };
		async Task<EmployeePayrollResponse> Submit()
		{
			(await Client.PatchAsJsonAsync(url + "/profile-details", patch, JsonOptions)).EnsureSuccessStatusCode();
			return (await Client.GetFromJsonAsync<EmployeePayrollResponse>(url, JsonOptions))!;
		}
		var original = await Submit();
		original.BankDetails?.AccountNumber.ShouldBeNullOrEmpty();
		var request = original.PendingBankReview.ShouldNotBeNull();
		request.SubmittedByMe.ShouldBeTrue();
		(await Submit()).PendingBankReview!.Id.ShouldBe(request.Id);
		var decision = $"{url}/bank-changes/{request.Id}/decision";
		using var reader = CreatePermissionClient(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View,
			ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.View);
		var restricted = await reader.GetFromJsonAsync<EmployeePayrollResponse>(url, JsonOptions);
		restricted!.PendingBankReview.ShouldBeNull();
		(await reader.PostAsJsonAsync(decision, true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await Client.PostAsJsonAsync(decision, true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		patch.BankDetails!.AccountNumber = "8888888888";
		(await Client.PatchAsJsonAsync(url + "/profile-details", patch, JsonOptions)).IsSuccessStatusCode.ShouldBeFalse();
		(await Client.PostAsJsonAsync(decision, false)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
		var replacement = (await Submit()).PendingBankReview!;
		replacement.Id.ShouldNotBe(request.Id);
		using var reviewer = await PayrollBankTest.CreateReviewerAsync(Factory);
		(await reviewer.PostAsJsonAsync(decision, true)).IsSuccessStatusCode.ShouldBeFalse();
		(await reviewer.PostAsJsonAsync($"{url}/bank-changes/{replacement.Id}/decision", false)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
		var rejected = await Client.GetFromJsonAsync<EmployeePayrollResponse>(url, JsonOptions);
		rejected!.PendingBankReview.ShouldBeNull();
		rejected.BankDetails?.AccountNumber.ShouldBeNullOrEmpty();
	}

	#region Tier 0 � Critical

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Get_Employee_Payroll()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayGet");
		var url = $"{BaseUrl}/{empId}/payroll";
		var seed = BuildPayrollContract();
		(await Client.PutAsJsonAsync(url, seed, JsonOptions)).EnsureSuccessStatusCode();
		await PayrollBankTest.ApproveAsync(Factory, url);
		using var response = await Client.GetAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
		var payroll = await response.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		payroll.ShouldNotBeNull();
		payroll.Id.ShouldBe(empId);
		payroll.BankDetails!.AccountNumber.ShouldBe(seed.BankDetails!.AccountNumber);
		payroll.SalaryDetails!.TotalWorkingHourPerMonth.ShouldBe(seed.SalaryDetails!.TotalWorkingHourPerMonth);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Update_Employee_Payroll()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayPut");

		var request = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BankName = "State Bank of India",
				BranchName = "Main Branch",
				AccountHolderName = "Test Employee",
				AccountNumber = "1234567890",
				IfscCode = "SBIN0001234",
			},
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "EMP001",
			},
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Update_Employee_Payroll_With_Employee_Edit_Without_Bulk_Operations()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayEditPerm");
		using var client = CreatePermissionClient(
			ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit,
			ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add);

		var response = await client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", BuildPayrollContract(), JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Employee_Payroll_Update_Without_Employee_Edit()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayNoEdit");
		using var client = CreatePermissionClient(
			ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add);

		var response = await client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", BuildPayrollContract(), JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
	}

	#endregion

	#region Tier 1 � Important

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Return_Error_For_Nonexistent_Employee()
	{
		var response = await Client.GetAsync($"{BaseUrl}/{Guid.NewGuid()}/payroll");

		response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Accept_Payroll_Update_With_Empty_PfRuleId_From_Form()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayEmptyPf");
		var earningComponent = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayEmptyPfE1");
		var deductionComponent = await PayrollTestHelper.CreateDeductionComponentAsync(Client, "PayEmptyPfD1");

		var json = $$"""
		{
		  "bankDetails": {
		    "bankName": "HDFC Bank",
		    "branchName": "Main Branch",
		    "accountHolderName": "Payroll Form Employee",
		    "accountNumber": "1234567890",
		    "ifscCode": "HDFC0001234"
		  },
		  "salaryDetails": {
		    "pfRuleId": "",
		    "epfNumber": "",
		    "uanNumber": "",
		    "punchId": "PAYEMPTY",
		    "totalWorkingHourPerMonth": 160
		  },
		  "earningComponents": [
		    {
		      "componentId": "{{earningComponent.Id}}",
		      "name": "{{earningComponent.Name}}",
		      "amount": 5000,
		      "isFixed": true
		    }
		  ],
		  "deductionComponents": [
		    {
		      "componentId": "{{deductionComponent.Id}}",
		      "name": "{{deductionComponent.Name}}",
		      "amount": 1200,
		      "isFixed": true
		    }
		  ]
		}
		""";

		var response = await Client.PutAsync(
			$"{BaseUrl}/{empId}/payroll",
			new StringContent(json, Encoding.UTF8, "application/json"));

		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Legacy_Payroll_Get_Should_Preserve_ApplicableMonth()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayApplicableMonth");
		var applicableMonth = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);

		var earningComponent = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayApplicableMonthE");
		var deductionComponent = await PayrollTestHelper.CreateDeductionComponentAsync(Client, "PayApplicableMonthD");
		var salaryResponse = await Client.PutAsJsonAsync(
			$"/api/payroll/employees/{empId}/salary-structure",
			new UpdateSalaryStructureDto
			{
				EarningComponents =
				[
					new SalaryComponentDto
					{
						ComponentId = earningComponent.Id,
						Name = earningComponent.Name,
						Amount = 5000m,
						IsFixed = true,
						IsTemp = false,
						ApplicableMonth = applicableMonth
					}
				],
				DeductionComponents =
				[
					new SalaryComponentDto
					{
						ComponentId = deductionComponent.Id,
						Name = deductionComponent.Name,
						Amount = 1000m,
						IsFixed = true,
						IsTemp = false,
						ApplicableMonth = applicableMonth
					}
				]
			},
			JsonOptions);
		var salaryBody = await salaryResponse.Content.ReadAsStringAsync();
		salaryResponse.StatusCode.ShouldBe(HttpStatusCode.OK, salaryBody);

		var response = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		var body = await response.Content.ReadAsStringAsync();
		response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
		var payroll = await response.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);

		payroll.ShouldNotBeNull();
		payroll.EarningComponents.ShouldNotBeNull();
		payroll.DeductionComponents.ShouldNotBeNull();
		payroll.EarningComponents[0].ApplicableMonth.ShouldBe(applicableMonth);
		payroll.DeductionComponents[0].ApplicableMonth.ShouldBe(applicableMonth);
	}
	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Update_Payroll_When_Form_Sends_Employee_Component_Row_Id()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayRowId");
		var earningComponent = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayRowIdE1");
		var deductionComponent = await PayrollTestHelper.CreateDeductionComponentAsync(Client, "PayRowIdD1");

		var salaryStructure = new UpdateSalaryStructureDto
		{
			EarningComponents = new List<SalaryComponentDto>
			{
				new()
				{
					ComponentId = earningComponent.Id,
					Name = earningComponent.Name,
					Amount = 5000m,
					IsFixed = true
				},
			},
			DeductionComponents = new List<SalaryComponentDto>
			{
				new()
				{
					ComponentId = deductionComponent.Id,
					Name = deductionComponent.Name,
					Amount = 1200m,
					IsFixed = true
				},
			},
		};

		var salaryResponse = await Client.PutAsJsonAsync(
			$"/api/payroll/employees/{empId}/salary-structure",
			salaryStructure,
			JsonOptions);
		salaryResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var getSalaryResponse = await Client.GetAsync($"/api/payroll/employees/{empId}/salary-structure");
		getSalaryResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var savedStructure = await getSalaryResponse.Content.ReadFromJsonAsync<SalaryStructureResponseDto>(JsonOptions);
		savedStructure.ShouldNotBeNull();
		savedStructure.EarningComponents.Count.ShouldBe(1);
		savedStructure.DeductionComponents.Count.ShouldBe(1);

		var request = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BankName = "HDFC Bank",
				BranchName = "Main Branch",
				AccountHolderName = "Payroll Row Employee",
				AccountNumber = "1234567890",
				IfscCode = "HDFC0001234",
			},
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "ROWID1",
			},
			EarningComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = savedStructure.EarningComponents[0].Id,
					Name = savedStructure.EarningComponents[0].Name,
					Amount = 5500m,
					IsFixed = true
				},
			},
			DeductionComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = savedStructure.DeductionComponents[0].Id,
					Name = savedStructure.DeductionComponents[0].Name,
					Amount = 1300m,
					IsFixed = true
				},
			},
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var getPayrollResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		var payroll = await getPayrollResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		payroll.ShouldNotBeNull();
		payroll.EarningComponents![0].ComponentId.ShouldBe(earningComponent.Id);
		payroll.EarningComponents[0].Amount.ShouldBe(5500m);
		payroll.DeductionComponents![0].ComponentId.ShouldBe(deductionComponent.Id);
		payroll.DeductionComponents[0].Amount.ShouldBe(1300m);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_ReSubmit_Payroll_With_Custom_Temporary_Earning_Component()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayTemp");
		var earningComponent = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayTempE1");
		var deductionComponent = await PayrollTestHelper.CreateDeductionComponentAsync(Client, "PayTempD1");

		var request = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BankName = "HDFC Bank",
				BranchName = "Main Branch",
				AccountHolderName = "Payroll Temp Employee",
				AccountNumber = "1234567890",
				IfscCode = "HDFC0001234",
			},
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "TEMP1",
			},
			EarningComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = earningComponent.Id,
					Name = earningComponent.Name,
					Amount = 5000m,
					IsFixed = true
				},
				new()
				{
					Name = "Temp earning",
					Amount = 10000m,
					IsFixed = false
				}
			},
			DeductionComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = deductionComponent.Id,
					Name = deductionComponent.Name,
					Amount = 1200m,
					IsFixed = true
				}
			}
		};

		var firstResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		firstResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var saved = await getResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		saved.ShouldNotBeNull();
		saved.EarningComponents.ShouldNotBeNull();

		var secondResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", saved, JsonOptions);
		secondResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var verifyResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		var verified = await verifyResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		verified.ShouldNotBeNull();
		verified.EarningComponents!.ShouldContain(x => x.Name == "Temp earning" && x.IsTemp == true);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Invalid_Deduction_ComponentId()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayBadDed");

		var request = new PayrollContract
		{
			DeductionComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = Guid.NewGuid(),
					Name = "Forged deduction",
					Amount = 100m,
					IsFixed = true
				}
			}
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var body = await response.Content.ReadAsStringAsync();
		body.ShouldNotContain("<html", Case.Insensitive);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Not_Link_Temporary_Component_By_Master_Name_On_RoundTrip()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayTempName");
		var earningComponent = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayTempSameName");
		var deductionComponent = await PayrollTestHelper.CreateDeductionComponentAsync(Client, "PayTempNameDed");

		var request = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BankName = "HDFC Bank",
				BranchName = "Payroll Branch",
				AccountHolderName = "Temp Name Employee",
				AccountNumber = "1234567890",
				IfscCode = "HDFC0001234"
			},
			EarningComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = earningComponent.Id,
					Name = earningComponent.Name,
					Amount = 5000m,
					IsFixed = true
				},
				new()
				{
					Name = earningComponent.Name,
					Amount = 750m,
					IsFixed = false,
					IsTemp = true
				}
			},
			DeductionComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = deductionComponent.Id,
					Name = deductionComponent.Name,
					Amount = 120m,
					IsFixed = true
				}
			}
		};

		var firstResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		firstResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		var saved = await getResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		saved.ShouldNotBeNull();
		saved.EarningComponents!.ShouldContain(x =>
			x.Name == earningComponent.Name &&
			x.Amount == 750m &&
			x.IsTemp == true &&
			x.ComponentId == null);

		var secondResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", saved, JsonOptions);
		secondResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var verifyResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		var verified = await verifyResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		verified.ShouldNotBeNull();
		verified.EarningComponents!.ShouldContain(x =>
			x.Name == earningComponent.Name &&
			x.Amount == 750m &&
			x.IsTemp == true &&
			x.ComponentId == null);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Should_Reject_Forged_ComponentId_Even_When_Custom_Row_Id_Is_Valid()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayForgedWithRow");

		var firstRequest = new PayrollContract
		{
			EarningComponents = new List<SalaryComponentContract>
			{
				new()
				{
					Name = "One time allowance",
					Amount = 900m,
					IsFixed = false,
					IsTemp = true
				}
			}
		};

		var firstResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", firstRequest, JsonOptions);
		firstResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		var saved = await getResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		saved.ShouldNotBeNull();
		var customRow = saved.EarningComponents!.Single(x => x.IsTemp == true);
		customRow.ComponentId = Guid.NewGuid();

		var forgedResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", saved, JsonOptions);

		forgedResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var body = await forgedResponse.Content.ReadAsStringAsync();
		body.ShouldNotContain("<html", Case.Insensitive);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Update_Full_Payroll_With_Components()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayFull");
		var earningComponent1 = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayFullE1");
		var earningComponent2 = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayFullE2");
		var deductionComponent = await PayrollTestHelper.CreateDeductionComponentAsync(Client, "PayFullD1");

		var request = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BankName = "HDFC Bank",
				BranchName = "Corporate Branch",
				AccountHolderName = "Full Payroll Employee",
				AccountNumber = "9876543210123",
				IfscCode = "HDFC0001234",
			},
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 180m,
				PunchId = "FULL001",
				EpfNumber = "AP/12345/1234567",
				UanNumber = "123456789012",
			},
			EarningComponents = new List<SalaryComponentContract>
			{
				new() { ComponentId = earningComponent1.Id, Name = earningComponent1.Name, Amount = 5000m },
				new() { ComponentId = earningComponent2.Id, Name = earningComponent2.Name, Amount = 3000m },
			},
			DeductionComponents = new List<SalaryComponentContract>
			{
				new() { ComponentId = deductionComponent.Id, Name = deductionComponent.Name, Amount = 1500m },
			},
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var body = await getResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.Id.ShouldBe(empId);
		body.EarningComponents.ShouldNotBeNull();
		body.DeductionComponents.ShouldNotBeNull();
		body.EarningComponents.Count.ShouldBe(2);
		body.DeductionComponents.Count.ShouldBe(1);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Update_Components_Using_Name_Only_When_Master_Unique()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayNameOnly");
		var earning = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayNameE");

		var request = new PayrollContract
		{
			SalaryDetails = new SalaryDetailsContract { PunchId = "NAME1" },
			EarningComponents = new List<SalaryComponentContract>
			{
				new() { Name = earning.Name, Amount = 4000m },
			},
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		var body = await getResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.EarningComponents.ShouldNotBeNull();
		body.EarningComponents.Count.ShouldBe(1);
		body.EarningComponents[0].ComponentId.ShouldBe(earning.Id);
		body.EarningComponents[0].Amount.ShouldBe(4000m);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Invalid_ComponentIds_Without_Deleting_Existing_Payroll()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayGuard");
		var earningComponent = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayGuardE1");
		var deductionComponent = await PayrollTestHelper.CreateDeductionComponentAsync(Client, "PayGuardD1");

		var baseline = new PayrollContract
		{
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "PAY-GUARD-1",
			},
			EarningComponents = new List<SalaryComponentContract>
			{
				new() { ComponentId = earningComponent.Id, Name = earningComponent.Name, Amount = 4200m },
			},
			DeductionComponents = new List<SalaryComponentContract>
			{
				new() { ComponentId = deductionComponent.Id, Name = deductionComponent.Name, Amount = 1200m },
			},
		};

		var baselineResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", baseline, JsonOptions);
		baselineResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var invalidUpdate = new PayrollContract
		{
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 168m,
				PunchId = "PAY-GUARD-2",
			},
			EarningComponents = new List<SalaryComponentContract>
			{
				new() { ComponentId = Guid.NewGuid(), Name = "Bad", Amount = 5000m },
			},
			DeductionComponents = new List<SalaryComponentContract>
			{
				new() { ComponentId = deductionComponent.Id, Name = deductionComponent.Name, Amount = 1500m },
			},
		};

		var invalidResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", invalidUpdate, JsonOptions);
		invalidResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		invalidResponse.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
		var invalidBody = await invalidResponse.Content.ReadAsStringAsync();
		invalidBody.ShouldNotContain("<html", Case.Insensitive);

		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var payload = await getResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		payload.ShouldNotBeNull();
		payload.EarningComponents.ShouldNotBeNull();
		payload.DeductionComponents.ShouldNotBeNull();
		payload.EarningComponents.Count.ShouldBe(1);
		payload.DeductionComponents.Count.ShouldBe(1);
		payload.EarningComponents[0].ComponentId.ShouldBe(earningComponent.Id);
		payload.EarningComponents[0].Amount.ShouldBe(4200m);
	}

	#endregion

	#region Tier 1.5 � Validation Edge Cases

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Negative_TotalWorkingHourPerMonth()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayNegHrs");

		var request = new PayrollContract
		{
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = -10m,
				PunchId = "NEGH",
			},
		};

		var before = await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll");
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		await response.ShouldRejectFieldsAsync("SalaryDetails.TotalWorkingHourPerMonth");
		(await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll")).ShouldBe(before);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_BankDetails_Without_BankName()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayNoBnk");

		var request = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BranchName = "Some Branch",
				AccountHolderName = "Test Employee",
				AccountNumber = "1234567890",
				IfscCode = "SBIN0001234",
			},
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "NOBNK",
			},
		};

		var before = await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll");
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		await response.ShouldRejectFieldsAsync("BankDetails.BankName");
		(await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll")).ShouldBe(before);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_BankDetails_Without_AccountHolderName()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayNoAccH");

		var request = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BankName = "SBI",
				BranchName = "Some Branch",
				AccountNumber = "1234567890",
				IfscCode = "SBIN0001234",
			},
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "NOACC",
			},
		};

		var before = await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll");
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		await response.ShouldRejectFieldsAsync("BankDetails.AccountHolderName");
		(await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll")).ShouldBe(before);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Invalid_IfscCode()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayBadIfsc");

		var request = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BankName = "SBI",
				BranchName = "Main Branch",
				AccountHolderName = "Test Employee",
				AccountNumber = "1234567890",
				IfscCode = "INVALID",
			},
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "BADIF",
			},
		};

		var before = await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll");
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		await response.ShouldRejectFieldsAsync("BankDetails.IfscCode");
		(await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll")).ShouldBe(before);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_NonNumeric_AccountNumber()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayBadAcc");

		var request = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BankName = "SBI",
				BranchName = "Main Branch",
				AccountHolderName = "Test Employee",
				AccountNumber = "ABCD1234XYZ",
				IfscCode = "SBIN0001234",
			},
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "BADAC",
			},
		};

		var before = await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll");
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		await response.ShouldRejectFieldsAsync("BankDetails.AccountNumber");
		(await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll")).ShouldBe(before);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Duplicate_EarningComponentIds()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayDupE");
		var earningComponent = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayDupE1");

		var request = new PayrollContract
		{
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "DUPE",
			},
			EarningComponents = new List<SalaryComponentContract>
			{
				new() { ComponentId = earningComponent.Id, Name = earningComponent.Name, Amount = 5000m },
				new() { ComponentId = earningComponent.Id, Name = earningComponent.Name, Amount = 3000m },
			},
		};

		var before = await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll");
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		await response.ShouldRejectFieldsAsync("EarningComponents");
		(await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll")).ShouldBe(before);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Duplicate_DeductionComponentIds()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayDupD");
		var deductionComponent = await PayrollTestHelper.CreateDeductionComponentAsync(Client, "PayDupD1");

		var request = new PayrollContract
		{
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "DUPD",
			},
			DeductionComponents = new List<SalaryComponentContract>
			{
				new() { ComponentId = deductionComponent.Id, Name = deductionComponent.Name, Amount = 1500m },
				new() { ComponentId = deductionComponent.Id, Name = deductionComponent.Name, Amount = 2000m },
			},
		};

		var before = await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll");
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		await response.ShouldRejectFieldsAsync("DeductionComponents");
		(await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll")).ShouldBe(before);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Empty_ComponentId_When_Supplied_As_Empty_Guid()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayEmptyC");

		var request = new PayrollContract
		{
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "EMPTYC",
			},
			EarningComponents = new List<SalaryComponentContract>
			{
				new() { ComponentId = Guid.Empty, Name = "X", Amount = 5000m },
			},
		};

		var before = await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll");
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		await response.ShouldRejectFieldsAsync("EarningComponents[0].ComponentId");
		(await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll")).ShouldBe(before);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Empty_PolicyOverride_AssignmentId_When_Disabling()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayEmptyOv");
		var existing = await SeedDuplicateEmployeeOverridePoliciesAsync(empId);

		var request = new PayrollContract
		{
			PolicyOverrideAction = "disable",
			PolicyOverride = new EmployeePayrollPolicyOverrideContract
			{
				AcademicYearId = Factory.SeededAcademicYearId,
				AssignmentId = Guid.Empty,
				EffectiveFrom = DateTime.Today,
			},
		};

		var before = await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll");
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		await response.ShouldRejectFieldsAsync("PolicyOverride.AssignmentId");
		(await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll")).ShouldBe(before);
		using var scope = Factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(Guid.Parse(TestAuthHandler.TestTenantId));
		var assignments = scope.ServiceProvider.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>();
		(await assignments.GetAsync(existing.SelectedAssignmentId)).IsActive.ShouldBeTrue();
		(await assignments.GetAsync(existing.CompetingAssignmentId)).IsActive.ShouldBeTrue();
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Pass_Selected_PolicyOverride_AssignmentId_When_Upserting()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayOverrideId");
		var context = await SeedDuplicateEmployeeOverridePoliciesAsync(empId);
		var previewResponse = await Client.PostAsJsonAsync("/api/hr/policy-assignments/impact-preview", new HrPolicyAssignmentImpactPreviewRequestDto
		{
			Action = HrPolicyAssignmentImpactService.EmployeeOverrideUpsertAction,
			AssignmentId = context.SelectedAssignmentId,
			Assignment = new CreateUpdateHrPolicyAssignmentDto
			{
				AcademicYearId = Factory.SeededAcademicYearId,
				TargetType = "employee",
				TargetKey = empId.ToString("D"),
				TargetDisplayName = "Selected payroll override",
				AttendancePolicyId = context.AttendancePolicyId,
				PayrollPolicyId = context.ReplacementPayrollPolicyId,
				LeavePolicyId = context.LeavePolicyId,
				EffectiveFrom = new DateTime(2026, 4, 1),
				IsActive = true,
				Priority = 100,
				AssignmentReason = "Selected payroll override"
			}
		}, JsonOptions);
		previewResponse.StatusCode.ShouldBe(HttpStatusCode.OK, await previewResponse.Content.ReadAsStringAsync());
		var preview = await previewResponse.Content.ReadFromJsonAsync<HrPolicyImpactPreviewDto>(JsonOptions);
		preview.ShouldNotBeNull();
		preview!.RequiresConfirmation.ShouldBeTrue();
		preview.ConfirmationToken.ShouldNotBeNullOrWhiteSpace();

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", new PayrollContract
		{
			PolicyOverrideAction = "upsert",
			PolicyOverride = new EmployeePayrollPolicyOverrideContract
			{
				AcademicYearId = Factory.SeededAcademicYearId,
				AssignmentId = context.SelectedAssignmentId,
				PayrollPolicyId = context.ReplacementPayrollPolicyId,
				AttendancePolicyId = context.AttendancePolicyId,
				LeavePolicyId = context.LeavePolicyId,
				EffectiveFrom = new DateTime(2026, 4, 1),
				AssignmentReason = "Selected payroll override",
				ConfirmationToken = preview.ConfirmationToken
			}
		}, JsonOptions);

		response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var assignmentRepository = scope.ServiceProvider.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>();
		using (currentTenant.Change(Guid.Parse(TestAuthHandler.TestTenantId)))
		{
			var selected = await assignmentRepository.GetAsync(context.SelectedAssignmentId);
			var competing = await assignmentRepository.GetAsync(context.CompetingAssignmentId);
			selected.PayrollPolicyId.ShouldBe(context.ReplacementPayrollPolicyId);
			selected.IsActive.ShouldBeTrue();
			competing.IsActive.ShouldBeFalse();
		}
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Reject_Zero_ComponentAmount()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayZeroAmt");
		var earningComponent = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayZeroA1");

		var request = new PayrollContract
		{
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 160m,
				PunchId = "ZEROAM",
			},
			EarningComponents = new List<SalaryComponentContract>
			{
				new() { ComponentId = earningComponent.Id, Name = earningComponent.Name, Amount = 0m },
			},
		};

		var before = await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll");
		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		await response.ShouldRejectAsync("HR:Employee:010215");
		(await Client.GetStringAsync($"{BaseUrl}/{empId}/payroll")).ShouldBe(before);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Save_Percentage_Earning_When_Amount_Is_Zero()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayPctEarnZero");
		var baseEarning = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayPctEarnBase");
		var earningName = $"PayPctEarn-{Guid.NewGuid():N}";
		var createResponse = await Client.PostAsJsonAsync(
			"/api/payroll/earning-components",
			new EarningComponentCreateRequestDto
			{
				EarningComponentName = earningName,
				EarningType = "FIXED",
				CalculationType = "PERCENTAGE",
				Percentage = 0m,
				SelectedEarningComponentId = baseEarning.Id,
				VisibleInPayslip = true,
			},
			JsonOptions);
		createResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
		var earningComponent = await createResponse.Content.ReadFromJsonAsync<ComponentCreateResponseDto>(JsonOptions);
		earningComponent.ShouldNotBeNull();

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", new PayrollContract
		{
			EarningComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = baseEarning.Id,
					Name = baseEarning.Name,
					Amount = 100m,
					IsFixed = true,
				},
				new()
				{
					ComponentId = earningComponent.Id,
					Name = earningName,
					Amount = 0m,
					IsFixed = true,
				},
			},
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payrollResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		payrollResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var payroll = await payrollResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		var savedEarning = payroll!.EarningComponents!.Single(x => x.ComponentId == earningComponent.Id);
		savedEarning.Amount.ShouldBe(0m);
		savedEarning.IsFixed.ShouldBe(false);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Save_ReAdded_Percentage_Deduction_When_Amount_Is_Zero()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayPctReAdd");
		var baseEarning = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayPctReAddBase");
		var deductionName = $"PayPctDed-{Guid.NewGuid():N}";
		var createResponse = await Client.PostAsJsonAsync(
			"/api/payroll/deduction-components",
			new DeductionComponentCreateRequestDto
			{
				DeductionComponentName = deductionName,
				DeductionType = "FIXED",
				CalculationType = "PERCENTAGE",
				Percentage = 12m,
				SelectedDeductionComponentId = baseEarning.Id,
				VisibleInPayslip = true,
			},
			JsonOptions);
		createResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
		var deductionComponent = await createResponse.Content.ReadFromJsonAsync<ComponentCreateResponseDto>(JsonOptions);
		deductionComponent.ShouldNotBeNull();

		var firstResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", new PayrollContract
		{
			EarningComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = baseEarning.Id,
					Name = baseEarning.Name,
					Amount = 100m,
					IsFixed = true,
				},
			},
			DeductionComponents = new List<SalaryComponentContract>
			{
				new() { ComponentId = deductionComponent.Id, Name = deductionName },
			},
		}, JsonOptions);
		firstResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var removeResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", new PayrollContract
		{
			EarningComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = baseEarning.Id,
					Name = baseEarning.Name,
					Amount = 100m,
					IsFixed = true,
				},
			},
			DeductionComponents = new List<SalaryComponentContract>(),
		}, JsonOptions);
		removeResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var reAddResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", new PayrollContract
		{
			EarningComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = baseEarning.Id,
					Name = baseEarning.Name,
					Amount = 100m,
					IsFixed = true,
				},
			},
			DeductionComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = deductionComponent.Id,
					Name = deductionName,
					Amount = 0m,
					IsFixed = true,
				},
			},
		}, JsonOptions);
		reAddResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payrollResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		payrollResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var payroll = await payrollResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		var savedDeduction = payroll!.DeductionComponents!.Single(x => x.ComponentId == deductionComponent.Id);
		savedDeduction.Amount.ShouldBe(12m);
		savedDeduction.IsFixed.ShouldBe(false);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Save_Percentage_Deduction_When_Amount_Is_Zero()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayPctDedZero");
		var baseEarning = await PayrollTestHelper.CreateEarningComponentAsync(Client, "PayPctDedZeroBase");
		var deductionName = $"PayPctDedZero-{Guid.NewGuid():N}";
		var createResponse = await Client.PostAsJsonAsync(
			"/api/payroll/deduction-components",
			new DeductionComponentCreateRequestDto
			{
				DeductionComponentName = deductionName,
				DeductionType = "FIXED",
				CalculationType = "PERCENTAGE",
				Percentage = 0m,
				SelectedDeductionComponentId = baseEarning.Id,
				VisibleInPayslip = true,
			},
			JsonOptions);
		createResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
		var deductionComponent = await createResponse.Content.ReadFromJsonAsync<ComponentCreateResponseDto>(JsonOptions);
		deductionComponent.ShouldNotBeNull();

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", new PayrollContract
		{
			EarningComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = baseEarning.Id,
					Name = baseEarning.Name,
					Amount = 100m,
					IsFixed = true,
				},
			},
			DeductionComponents = new List<SalaryComponentContract>
			{
				new()
				{
					ComponentId = deductionComponent.Id,
					Name = deductionName,
					Amount = 0m,
					IsFixed = true,
				},
			},
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);

		var payrollResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		payrollResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var payroll = await payrollResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		var savedDeduction = payroll!.DeductionComponents!.Single(x => x.ComponentId == deductionComponent.Id);
		savedDeduction.Amount.ShouldBe(0m);
		savedDeduction.IsFixed.ShouldBe(false);
	}

	[Fact]
	[TestTier(TestTraits.Tiers.Important)]
	public async Task Should_Accept_TotalWorkingHourPerMonth_Zero()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayZeroHrs");

		var request = new PayrollContract
		{
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 0m,
				PunchId = "ZEROS",
			},
		};

		var response = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.OK);
	}

	#endregion

	#region Tier 2 � Extended

	[Fact]
	[TestTier(TestTraits.Tiers.Extended)]
	public async Task Should_Update_Then_Verify_Bank_Details()
	{
		var empId = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayVerify");

		var request = new PayrollContract
		{
			BankDetails = new BankDetailsContract
			{
				BankName = "ICICI Bank",
				BranchName = "Tech Park Branch",
				AccountHolderName = "Verify Employee",
				AccountNumber = "5555666677778888",
				IfscCode = "ICIC0009999",
			},
			SalaryDetails = new SalaryDetailsContract
			{
				TotalWorkingHourPerMonth = 172m,
				PunchId = "VFY001",
			},
		};

		var putResponse = await Client.PutAsJsonAsync($"{BaseUrl}/{empId}/payroll", request, JsonOptions);
		putResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		await PayrollBankTest.ApproveAsync(Factory, $"{BaseUrl}/{empId}/payroll");
		var getResponse = await Client.GetAsync($"{BaseUrl}/{empId}/payroll");
		getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
		var body = await getResponse.Content.ReadFromJsonAsync<EmployeePayrollResponse>(JsonOptions);
		body.ShouldNotBeNull();
		body.BankDetails.ShouldNotBeNull();
		body.BankDetails.BankName.ShouldBe("ICICI Bank");
		body.BankDetails.AccountNumber.ShouldBe("5555666677778888");
		body.SalaryDetails.ShouldNotBeNull();
		body.SalaryDetails.TotalWorkingHourPerMonth.ShouldBe(172m);
	}

	#endregion


	[Fact]
	public async Task ProfileDetailsPatch_Preserves_Components_And_Omitted_Groups()
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "ProfilePatch");
		var initial = BuildPayrollContract();
		initial.EarningComponents = [new SalaryComponentContract { Name = "One-time award", Amount = 500m, IsFixed = true, IsTemp = true, ApplicableMonth = new DateTime(2026, 10, 1) }];
		(await Client.PutAsJsonAsync($"{BaseUrl}/{id}/payroll", initial, JsonOptions)).StatusCode.ShouldBe(HttpStatusCode.OK);
		await PayrollBankTest.ApproveAsync(Factory, $"{BaseUrl}/{id}/payroll");
		var before = await Client.GetFromJsonAsync<EmployeePayrollResponse>($"{BaseUrl}/{id}/payroll", JsonOptions);
		var response = await Client.PatchAsJsonAsync($"{BaseUrl}/{id}/payroll/profile-details", new EmployeePayrollProfileDetailsPatch {
			BankDetails = new BankDetailsContract { BankName = "Updated Bank", BranchName = "New Branch", AccountHolderName = "Test Employee", AccountNumber = "9876543210", IfscCode = "SBIN0001234" }
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
		await PayrollBankTest.ApproveAsync(Factory, $"{BaseUrl}/{id}/payroll");
		var after = await Client.GetFromJsonAsync<EmployeePayrollResponse>($"{BaseUrl}/{id}/payroll", JsonOptions);
		after!.BankDetails!.BankName.ShouldBe("Updated Bank");
		System.Text.Json.JsonSerializer.Serialize(after.SalaryDetails).ShouldBe(System.Text.Json.JsonSerializer.Serialize(before!.SalaryDetails));
		System.Text.Json.JsonSerializer.Serialize(after.EarningComponents).ShouldBe(System.Text.Json.JsonSerializer.Serialize(before.EarningComponents));
		System.Text.Json.JsonSerializer.Serialize(after.DeductionComponents).ShouldBe(System.Text.Json.JsonSerializer.Serialize(before.DeductionComponents));
	}

	[Fact]
	public async Task ProfileDetailsPatch_Preserves_Locked_Payroll_And_Monthly_Adjustments()
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PatchHistory");
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		var snapshotId = Guid.NewGuid();
		var adjustmentId = Guid.NewGuid();
		string beforeSnapshot;
		string beforeAdjustment;
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
		{
			var snapshots = scope.ServiceProvider.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>();
			var adjustments = scope.ServiceProvider.GetRequiredService<IRepository<PayrollAdjustment, Guid>>();
			var snapshot = new PayrollRunItemSnapshot(snapshotId, tenantId, "2026-09", id) { GrossSalary = 40000m, NetPay = 38000m, EarningComponentsJson = "[{\"name\":\"Basic\",\"amount\":40000}]" };
			snapshot.MarkLocked();
			await snapshots.InsertAsync(snapshot, autoSave: true);
			await adjustments.InsertAsync(new PayrollAdjustment(adjustmentId, tenantId, "2026-10", id, "Monthly award", 500m, true, "Test monthly reason"), autoSave: true);
			beforeSnapshot = System.Text.Json.JsonSerializer.Serialize(await snapshots.GetAsync(snapshotId));
			beforeAdjustment = System.Text.Json.JsonSerializer.Serialize(await adjustments.GetAsync(adjustmentId));
		}
		var response = await Client.PatchAsJsonAsync($"{BaseUrl}/{id}/payroll/profile-details", new EmployeePayrollProfileDetailsPatch { AttendanceIntegration = new EmployeeAttendanceIntegration { PunchId = "NEWPUNCH", TotalWorkingHourPerMonth = 168m } }, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
		using (var scope = Factory.Services.CreateScope())
		using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId))
		{
			var snapshots = scope.ServiceProvider.GetRequiredService<IRepository<PayrollRunItemSnapshot, Guid>>();
			var adjustments = scope.ServiceProvider.GetRequiredService<IRepository<PayrollAdjustment, Guid>>();
			System.Text.Json.JsonSerializer.Serialize(await snapshots.GetAsync(snapshotId)).ShouldBe(beforeSnapshot);
			System.Text.Json.JsonSerializer.Serialize(await adjustments.GetAsync(adjustmentId)).ShouldBe(beforeAdjustment);
		}
	}

	[Fact]
	public async Task ProfileDetailsPatch_Rejects_Invalid_Group_Atomically()
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PatchInvalid");
		(await Client.PutAsJsonAsync($"{BaseUrl}/{id}/payroll", BuildPayrollContract(), JsonOptions)).EnsureSuccessStatusCode();
		await PayrollBankTest.ApproveAsync(Factory, $"{BaseUrl}/{id}/payroll");
		var response = await Client.PatchAsJsonAsync($"{BaseUrl}/{id}/payroll/profile-details", new EmployeePayrollProfileDetailsPatch {
			BankDetails = new BankDetailsContract { BankName = "Should not save", AccountHolderName = "Test", AccountNumber = "1234567890", IfscCode = "SBIN0001234" },
			AttendanceIntegration = new EmployeeAttendanceIntegration { TotalWorkingHourPerMonth = -1 }
		}, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		var after = await Client.GetFromJsonAsync<EmployeePayrollResponse>($"{BaseUrl}/{id}/payroll", JsonOptions);
		after!.BankDetails!.BankName.ShouldBe("State Bank of India");
	}

	[Theory]
	[InlineData("{\"earningComponents\":[]}")]
	[InlineData("{\"salaryDetails\":{\"quotedMonthlyAmount\":1}}")]
	[InlineData("{\"policyOverrideAction\":\"disable\"}")]
	[InlineData("{}")]
	public async Task ProfileDetailsPatch_Rejects_NonProfile_Fields(string json)
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PatchShape");
		var response = await Client.PatchAsync($"{BaseUrl}/{id}/payroll/profile-details", new StringContent(json, Encoding.UTF8, "application/json"));
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
	}

	[Theory]
	[InlineData(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit)]
	[InlineData(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add)]
	public async Task ProfileDetailsPatch_Requires_Both_Permissions(string onlyPermission)
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PatchPermission");
		using var client = CreatePermissionClient(onlyPermission);
		var response = await client.PatchAsJsonAsync($"{BaseUrl}/{id}/payroll/profile-details", new EmployeePayrollProfileDetailsPatch { AttendanceIntegration = new EmployeeAttendanceIntegration { PunchId = "TEST" } }, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
	}


	[Fact]
	public async Task ProfileDetailsPatch_Rejects_CrossTenant_Employee()
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PatchTenant");
		var before = await Client.GetStringAsync($"{BaseUrl}/{id}/payroll");
		using var client = await Factory.CreateOtherSchoolAdminAsync();
		client.DefaultRequestHeaders.Add(AlwaysGrantPermissionChecker.TestPermissionsHeader, string.Join(",",
			ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit,
			ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add));
		var response = await client.PatchAsJsonAsync($"{BaseUrl}/{id}/payroll/profile-details", new EmployeePayrollProfileDetailsPatch { AttendanceIntegration = new EmployeeAttendanceIntegration { PunchId = "TEST" } }, JsonOptions);
		await response.ShouldDenyWithoutDataAsync("bankDetails");
		(await Client.GetStringAsync($"{BaseUrl}/{id}/payroll")).ShouldBe(before);
	}

	[Fact]
	public async Task ProfileDetailsPatch_Rejects_User_Without_Employee_Scope()
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PatchScope");
		using var client = CreatePermissionClient(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit, ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add);
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, Guid.NewGuid().ToString());
		client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "teacher");
		var response = await client.PatchAsJsonAsync($"{BaseUrl}/{id}/payroll/profile-details", new EmployeePayrollProfileDetailsPatch { AttendanceIntegration = new EmployeeAttendanceIntegration { PunchId = "TEST" } }, JsonOptions);
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Payroll_requires_both_employee_and_salary_view(bool employeeView)
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayScope");
		var url = $"{BaseUrl}/{id}/payroll";
		var seed = BuildPayrollContract();
		(await Client.PutAsJsonAsync(url, seed, JsonOptions)).EnsureSuccessStatusCode();
		using var reader = CreatePermissionClient(employeeView ? ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View :
			ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.View);
		using var response = await reader.GetAsync(url);
		response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
		(await response.Content.ReadAsStringAsync()).ShouldNotContain(seed.BankDetails!.AccountNumber!);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	[TestTier(TestTraits.Tiers.Critical)]
	public async Task Payroll_readers_need_both_edit_actions_for_full_bank_account(bool employeeEdit, bool payrollEdit)
	{
		var id = await EmployeeTestHelper.CreateEmployeeAndGetIdAsync(Client, "PayMask");
		var url = $"{BaseUrl}/{id}/payroll";
		var seed = BuildPayrollContract();
		(await Client.PutAsJsonAsync(url, seed, JsonOptions)).EnsureSuccessStatusCode();
		await PayrollBankTest.ApproveAsync(Factory, url);
		var grants = new List<string> { ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View,
			ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.View };
		if (employeeEdit) grants.Add(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.Edit);
		if (payrollEdit) grants.Add(ShikshaMitraSubmodulePermissions.HR.PayrollManagement_PayrollStructure.Add);
		using var reader = CreatePermissionClient(grants.ToArray());
		var result = await reader.GetFromJsonAsync<EmployeePayrollResponse>(url, JsonOptions);
		var number = seed.BankDetails!.AccountNumber!;
		result!.BankDetails!.AccountNumber.ShouldBe(employeeEdit && payrollEdit ? number : "XXXX" + number[^4..]);
	}

	[Fact, TestTier(TestTraits.Tiers.Critical)]
	public async Task Directory_readers_cannot_see_personal_tax_or_identity_numbers()
	{
		var employee = await EmployeeTestHelper.CreateEmployeeAsync(Client, "PrivateIds");
		using var reader = CreatePermissionClient(ShikshaMitraSubmodulePermissions.HR.Employee_EmployeeList.View);
		var path = $"{BaseUrl}/{employee.Id}/personal-info";
		var full = await Client.GetStringAsync(path);
		var limited = await reader.GetStringAsync(path);
		foreach (var value in new[] { employee.PanNo, employee.AdharNo })
		{
			value.ShouldNotBeNullOrWhiteSpace();
			full.ShouldContain(value!);
			limited.ShouldNotContain(value!);
		}
	}

	private HttpClient CreatePermissionClient(params string[] permissions)
	{
		var client = Factory.CreateClient();
		client.DefaultRequestHeaders.Add(
			AlwaysGrantPermissionChecker.TestPermissionsHeader,
			permissions.Length == 0 ? "__none__" : string.Join(",", permissions));
		return client;
	}

	private static PayrollContract BuildPayrollContract() => new()
	{
		BankDetails = new BankDetailsContract
		{
			BankName = "State Bank of India",
			BranchName = "Main Branch",
			AccountHolderName = "Test Employee",
			AccountNumber = "1234567890",
			IfscCode = "SBIN0001234",
		},
		SalaryDetails = new SalaryDetailsContract
		{
			TotalWorkingHourPerMonth = 160m,
			PunchId = "EMP001",
		},
	};

	private async Task<PolicyOverrideSeedContext> SeedDuplicateEmployeeOverridePoliciesAsync(Guid employeeId)
	{
		using var scope = Factory.Services.CreateScope();
		var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
		var workCalendarRepository = scope.ServiceProvider.GetRequiredService<IRepository<WorkCalendarPolicy, Guid>>();
		var payrollRepository = scope.ServiceProvider.GetRequiredService<IRepository<PayrollPolicy, Guid>>();
		var attendanceRepository = scope.ServiceProvider.GetRequiredService<IRepository<AttendancePolicy, Guid>>();
		var leavePolicyRepository = scope.ServiceProvider.GetRequiredService<IRepository<LeavePolicy, Guid>>();
		var assignmentRepository = scope.ServiceProvider.GetRequiredService<IRepository<HrPolicyAssignment, Guid>>();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);

		using (currentTenant.Change(tenantId))
		{
			var leavePolicy = (await leavePolicyRepository.GetListAsync(x =>
					x.AcademicYearId == Factory.SeededAcademicYearId &&
					x.IsDefault &&
					x.IsActive))
				.First();
			var calendar = await workCalendarRepository.InsertAsync(new WorkCalendarPolicy(
				Guid.NewGuid(),
				tenantId,
				Factory.SeededAcademicYearId,
				$"Payroll Override Calendar {Guid.NewGuid():N}",
				HrPolicyStatus.Active,
				new DateTime(2026, 4, 1),
				new DateTime(2027, 3, 31),
				AttendanceWeeklyOffPattern.SaturdaySunday,
				[],
				WorkCalendarHolidaySyncMode.LinkedWithOverrides), autoSave: true);
			var existingPayroll = await payrollRepository.InsertAsync(new PayrollPolicy(
				Guid.NewGuid(),
				tenantId,
				Factory.SeededAcademicYearId,
				calendar.Id,
				$"Existing Override Payroll {Guid.NewGuid():N}",
				HrPolicyStatus.Active,
				false,
				DayCalculationType.WorkingDays,
				null,
				[],
				SaturdayWorkPolicy.FullDay,
				[],
				[]), autoSave: true);
			var replacementPayroll = await payrollRepository.InsertAsync(new PayrollPolicy(
				Guid.NewGuid(),
				tenantId,
				Factory.SeededAcademicYearId,
				calendar.Id,
				$"Replacement Override Payroll {Guid.NewGuid():N}",
				HrPolicyStatus.Active,
				false,
				DayCalculationType.TotalMonthDays,
				null,
				[],
				SaturdayWorkPolicy.FullDay,
				[],
				[]), autoSave: true);
			var attendance = await attendanceRepository.InsertAsync(new AttendancePolicy(
				Guid.NewGuid(),
				tenantId,
				Factory.SeededAcademicYearId,
				calendar.Id,
				$"Override Attendance {Guid.NewGuid():N}",
				HrPolicyStatus.Active,
				false,
				AttendanceCaptureMode.ManualStatus,
				75,
				50,
				0,
				AttendanceMissingPunchBehavior.RequiresReview,
				true,
				0,
				0,
				AttendancePenaltyType.None,
				0,
				false,
				0,
				false,
				null,
				0,
				AttendanceHolidayWorkBehavior.Paid,
				false), autoSave: true);
			var targetKey = employeeId.ToString("D").ToLowerInvariant();
			var competing = await assignmentRepository.InsertAsync(new HrPolicyAssignment(
				Guid.NewGuid(),
				tenantId,
				Factory.SeededAcademicYearId,
				HrPolicyAssignmentTargetType.Employee,
				targetKey,
				"Competing payroll override",
				attendance.Id,
				existingPayroll.Id,
				leavePolicy.Id,
				new DateTime(2026, 4, 1),
				null,
				true,
				200,
				"Competing payroll override"), autoSave: true);
			var selected = await assignmentRepository.InsertAsync(new HrPolicyAssignment(
				Guid.NewGuid(),
				tenantId,
				Factory.SeededAcademicYearId,
				HrPolicyAssignmentTargetType.Employee,
				targetKey,
				"Selected payroll override",
				attendance.Id,
				existingPayroll.Id,
				leavePolicy.Id,
				new DateTime(2026, 4, 1),
				null,
				true,
				100,
				"Selected payroll override"), autoSave: true);

			return new PolicyOverrideSeedContext(selected.Id, competing.Id, attendance.Id, replacementPayroll.Id, leavePolicy.Id);
		}
	}

	private sealed record PolicyOverrideSeedContext(
		Guid SelectedAssignmentId,
		Guid CompetingAssignmentId,
		Guid AttendancePolicyId,
		Guid ReplacementPayrollPolicyId,
		Guid LeavePolicyId);
}

internal static class PayrollBankTest
{
	internal static async Task<System.Net.Http.HttpClient> CreateReviewerAsync(ShikshaMitraApiTestFactory factory)
	{
		var id = Guid.NewGuid();
		var school = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using var tenant = services.GetRequiredService<ICurrentTenant>().Change(school);
		using var unit = services.GetRequiredService<Volo.Abp.Uow.IUnitOfWorkManager>().Begin(new Volo.Abp.Uow.AbpUnitOfWorkOptions(), requiresNew: true);
		var db = await services.GetRequiredService<Volo.Abp.EntityFrameworkCore.IDbContextProvider<ShikshaMitra.EntityFrameworkCore.ShikshaMitraDbContext>>().GetDbContextAsync();
		db.Add(new Volo.Abp.Identity.IdentityUser(id, $"reviewer-{id:N}", $"{id:N}@example.invalid", school));
		db.Add(new ShikshaMitra.Security.UserScope.UserScopeAssignment(Guid.NewGuid(), school, userId: id));
		await unit.CompleteAsync();
		var reviewer = factory.CreateClient();
		reviewer.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, id.ToString());
		return reviewer;
	}

	internal static async Task ApproveAsync(ShikshaMitraApiTestFactory factory, string url)
	{
		using var reviewer = await CreateReviewerAsync(factory);
		var payroll = await reviewer.GetFromJsonAsync<EmployeePayrollResponse>(url);
		var pending = payroll!.PendingBankReview.ShouldNotBeNull();
		pending.SubmittedByMe.ShouldBeFalse();
		(await reviewer.PostAsJsonAsync($"{url}/bank-changes/{pending.Id}/decision", true)).EnsureSuccessStatusCode();
	}
}
