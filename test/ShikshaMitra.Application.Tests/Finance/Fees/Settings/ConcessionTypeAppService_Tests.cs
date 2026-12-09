using ShikshaMitra.Common;
using ShikshaMitra.Finance.Fees.ConcessionRequests;
using ShikshaMitra.Finance.Fees.Concessions;
using ShikshaMitra.Finance.Fees.Settings.ConcessionType;
using ShikshaMitra.Finance.Fees.Settings.ConcessionType.Dtos;
using ShikshaMitra.Security.UserScope;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.AcademicSetups.EducationBoards;
using ShikshaMitra.TenantSettings.AcademicYears;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using ConcessionTypeEntity = ShikshaMitra.Finance.Fees.Settings.ConcessionTypes.ConcessionType;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Xunit;

namespace ShikshaMitra.Finance.Fees.Settings;

public class ConcessionTypeAppService_Tests :
	ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	[Fact]
	public async Task Version_Choices_Update_Scoped_Displays_And_Preserve_Pending_Request_Snapshots()
	{
		var tenantId = Guid.NewGuid();
		using var tenant = GetRequiredService<ICurrentTenant>().Change(tenantId);
		var reviewer = new IdentityUser(Guid.NewGuid(), "concession-type-editor", "type-editor@example.test", tenantId);
		await GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(reviewer, autoSave: true);
		await GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
			new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: reviewer.Id), autoSave: true);
		using var principal = GetRequiredService<ICurrentPrincipalAccessor>().Change(new ClaimsPrincipal(new ClaimsIdentity(
			[new Claim(AbpClaimTypes.UserId, reviewer.Id.ToString()), new Claim(AbpClaimTypes.TenantId, tenantId.ToString())], "Test")));

		var start = new DateTime(2026, 4, 1);
		var end = start.AddYears(1).AddDays(-1);
		var year = new AcademicYear(Guid.NewGuid(), tenantId, "Concession revision test", start, end);
		var board = new EducationBoard(Guid.NewGuid(), tenantId, EducationBoardType.CBSE, year.Id, start, end);
		var medium = new EducationMedium(Guid.NewGuid(), tenantId, "English", board.Id);
		var stage = new EducationMediumStage(Guid.NewGuid(), tenantId, "Primary", null, medium.Id);
		var standard = new Standard(Guid.NewGuid(), tenantId, "Class 3", 3, stage.Id, null);
		var student = new Student(Guid.NewGuid(), tenantId, "Test", null, "Student", year.Id, board.Id,
			medium.Id, stage.Id, standard.Id, status: StudentLifeCycleStatusEnum.Enrolled);
		await GetRequiredService<IRepository<AcademicYear, Guid>>().InsertAsync(year, autoSave: true);
		await GetRequiredService<IRepository<EducationBoard, Guid>>().InsertAsync(board, autoSave: true);
		await GetRequiredService<IRepository<EducationMedium, Guid>>().InsertAsync(medium, autoSave: true);
		await GetRequiredService<IRepository<EducationMediumStage, Guid>>().InsertAsync(stage, autoSave: true);
		await GetRequiredService<IRepository<Standard, Guid>>().InsertAsync(standard, autoSave: true);
		await GetRequiredService<IRepository<Student, Guid>>().InsertAsync(student, autoSave: true);
		var types = GetRequiredService<IRepository<ConcessionTypeEntity, Guid>>();
		var requests = GetRequiredService<IRepository<ConcessionRequest, Guid>>();
		var type = new ConcessionTypeEntity(Guid.NewGuid(), tenantId, year.Id, "Original name");
		await types.InsertAsync(type, autoSave: true);
		ConcessionRequest Request(ConcessionRequestStatus status) => new(Guid.NewGuid(), tenantId, student.Id,
			Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), type.Id, year.Id, board.Id, medium.Id, standard.Id,
			Guid.NewGuid(), null, status);
		var draft = await requests.InsertAsync(Request(ConcessionRequestStatus.Draft), autoSave: true);
		var pending = await requests.InsertAsync(Request(ConcessionRequestStatus.Pending), autoSave: true);
		var service = GetRequiredService<IConcessionTypeAppService>();
		var usage = await service.GetAsync(type.Id);
		Assert.Equal(1, usage.EligibleDraftRequestCount);
		Assert.Equal(1, usage.EligibleHistoricalRequestCount);
		await service.UpdateAsync(type.Id, new ConcessionTypeRequest
		{
			Name = "New requests only", Documents = [], ConcurrencyStamp = usage.ConcurrencyStamp
		});
		var future = await types.GetAsync(type.Id);
		Assert.Equal("New requests only", future.Name);
		Assert.Equal("Original name", future.OriginalRequestName);
		Assert.Null((await requests.GetAsync(draft.Id)).ConcessionTypeNameSnapshot);
		Assert.Null((await requests.GetAsync(pending.Id)).ConcessionTypeDisplayName);

		var update = new ConcessionTypeRequest
		{
			Name = "New and draft requests", Documents = [], ConcurrencyStamp = future.ConcurrencyStamp,
			UpdateExistingUses = true, ExpectedDraftRequestCount = 1, ExpectedHistoricalRequestCount = 1
		};
		await Assert.ThrowsAsync<UserFriendlyException>(() => service.UpdateAsync(type.Id, update));
		update.ExistingUsesChangeReason = "Correct the editable draft label";
		await service.UpdateAsync(type.Id, update);
		Assert.Equal("New and draft requests", (await requests.GetAsync(draft.Id)).ConcessionTypeNameSnapshot);
		Assert.Null((await requests.GetAsync(pending.Id)).ConcessionTypeNameSnapshot);
		Assert.Equal("New and draft requests", (await requests.GetAsync(pending.Id)).ConcessionTypeDisplayName);
		Assert.Equal(ConcessionRequestStatus.Pending, (await requests.GetAsync(pending.Id)).Status);
		Assert.Equal("Original name", (await types.GetAsync(type.Id)).OriginalRequestName);

		var lastVersion = await service.GetAsync(type.Id);
		var archived = await service.UpdateStatusAsync(type.Id, new ConcessionTypeStatusUpdateRequest
		{
			IsActive = false,
			ConcurrencyStamp = lastVersion.ConcurrencyStamp,
			DeactivationReason = "Archived from new request choices"
		});

		Assert.False(archived.IsActive);
		Assert.DoesNotContain((await service.GetListAsync(year.Id)).Items, item => item.Id == type.Id);
		Assert.Equal(type.Id, (await requests.GetAsync(draft.Id)).ConcessionTypeId);
		Assert.Equal(ConcessionRequestStatus.Draft, (await requests.GetAsync(draft.Id)).Status);
		Assert.Equal(type.Id, (await requests.GetAsync(pending.Id)).ConcessionTypeId);
		Assert.Equal(ConcessionRequestStatus.Pending, (await requests.GetAsync(pending.Id)).Status);
	}

	[Fact]
	public async Task Update_Preserves_Legacy_Discount_Type_And_Unchanged_Document_Identity()
	{
		var repository = GetRequiredService<IRepository<ConcessionTypeEntity, Guid>>();
		var service = GetRequiredService<IConcessionTypeAppService>();
		var concessionType = new ConcessionTypeEntity(
			Guid.NewGuid(), null, Guid.NewGuid(), "Sibling Discount", "Before",
			discountType: AmountType.Flat);
		concessionType.AddDocument("Sibling proof", 5 * 1024 * 1024,
			[DocumentType.Pdf, DocumentType.Jpg]);
		await repository.InsertAsync(concessionType, autoSave: true);
		var documentId = concessionType.ConcessionTypeDocuments.Single().Id;

		await service.UpdateAsync(concessionType.Id, new ConcessionTypeRequest
		{
			Name = "Sibling Discount",
			Description = "After",
			Documents =
			[
				new ConcessionTypeDocumentDto
				{
					DocumentName = "Sibling proof",
					MaxFileSizeBytes = 5 * 1024 * 1024,
					AcceptedFormats = [DocumentType.Jpg, DocumentType.Pdf],
					IsRequired = true
				}
			]
		});

		var updated = await repository.GetAsync(concessionType.Id);
		Assert.Equal(AmountType.Flat, updated.DiscountType);
		Assert.Equal("After", updated.Description);
		Assert.Equal(documentId, updated.ConcessionTypeDocuments.Single().Id);
	}
}
