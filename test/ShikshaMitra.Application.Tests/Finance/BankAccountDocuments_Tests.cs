using System;
using System.Text;
using System.Threading.Tasks;
using ShikshaMitra.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Settings.Dtos;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Validation;
using Xunit;

namespace ShikshaMitra.Finance.Settings;

public partial class SettingsTableFilters_Tests
{
	[Fact]
	public async Task Bank_account_document_is_validated_preserved_replaced_removed_and_tenant_scoped()
	{
		using var school = BeginSchool();
		var year = await YearAsync();
		var service = GetRequiredService<IBankAccountAppService>();
		var bytes = Encoding.ASCII.GetBytes("%PDF-1.7 bank evidence");
		var input = new CreateBankAccountRequest
		{
			BankName = "Example bank", BranchName = "Branch", AccountHolderName = "School",
			AccountNumber = "1234567890", IfscCode = "ABCD0123456",
			Document = new BankAccountDocumentUpload { FileName = "proof.pdf", Content = [1, 2, 3, 4] }
		};
		await Should.ThrowAsync<UserFriendlyException>(() => service.CreateAsync(year, input));
		input.Document.Content = [];
		await Should.ThrowAsync<UserFriendlyException>(() => service.CreateAsync(year, input));
		input.Document.Content = new byte[5 * 1024 * 1024 + 1];
		await Should.ThrowAsync<AbpValidationException>(() => service.CreateAsync(year, input));
		input.Document.Content = bytes;
		var bank = await service.CreateAsync(year, input);
		bank.Document.ShouldNotBeNull().FileName.ShouldBe("proof.pdf");
		(await service.GetDocumentInfoAsync(bank.Id)).Document.ShouldNotBeNull().Size.ShouldBe(bytes.Length);
		(await service.DownloadDocumentAsync(bank.Id)).Content.ShouldBe(bytes);
		(await service.GetListAsync(year)).Items.ShouldAllBe(x => x.Document == null);

		using (BeginSchool())
		{
			await Should.ThrowAsync<EntityNotFoundException>(() => service.GetDocumentInfoAsync(bank.Id));
			await Should.ThrowAsync<EntityNotFoundException>(() => service.DownloadDocumentAsync(bank.Id));
		}

		var update = new UpdateBankAccountRequest
		{
			BankName = bank.BankName, BranchName = bank.BranchName, AccountHolderName = bank.AccountHolderName,
			AccountNumber = bank.AccountNumber!, IfscCode = bank.IfscCode, AccountType = bank.AccountType,
			ConcurrencyStamp = bank.ConcurrencyStamp
		};
		bank = await service.UpdateAsync(bank.Id, update);
		bank.Document.ShouldNotBeNull().FileName.ShouldBe("proof.pdf");
		update.ConcurrencyStamp = bank.ConcurrencyStamp;
		update.Document = new BankAccountDocumentUpload { FileName = "replacement.pdf", Content = bytes };
		bank = await service.UpdateAsync(bank.Id, update);
		(await service.DownloadDocumentAsync(bank.Id)).FileName.ShouldBe("replacement.pdf");
		update.ConcurrencyStamp = bank.ConcurrencyStamp;
		update.Document = null;
		update.RemoveDocument = true;
		await service.UpdateAsync(bank.Id, update);
		(await service.GetDocumentInfoAsync(bank.Id)).Document.ShouldBeNull();
		await Should.ThrowAsync<UserFriendlyException>(() => service.DownloadDocumentAsync(bank.Id));
	}
}
