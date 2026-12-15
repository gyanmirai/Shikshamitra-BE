using System;
using System.Threading.Tasks;
using ShikshaMitra.Students.Records;
using ShikshaMitra.Students.StudentRecords;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Data;
using Xunit;

namespace ShikshaMitra.Students.StudentEnrollments.Admissions;

public partial class AdmissionWorkflowRuntimeIntegration_Tests
{
	[Fact]
	public Task Certificate_design_catalogue_freezes_published_revisions_and_preserves_legacy_issuance() => RunCertificationScenarioAsync(async () =>
	{
		var service = GetRequiredService<IStudentCertificateDesignTemplateAppService>();
		var resolver = GetRequiredService<StudentCertificateDesignTemplateAppService>();
		const StudentCertificateType type = StudentCertificateType.Bonafide;
		Task<StudentCertificateDesignRevisionDto?> ResolveAsync(Guid? id) =>
			WithUnitOfWorkAsync(() => resolver.ResolveForIssuanceAsync(type, id));
		var design = await service.GetStarterAsync(type);
		var input = new SaveStudentCertificateDesignTemplateDto { CertificateType = type, Name = "  First design  ", Design = design };
		var first = await service.SaveDraftAsync(input);
		first.Name.ShouldBe("First design");
		first.DraftVersion.ShouldBe(1);
		(await service.GetOptionsAsync(type)).ShouldBeEmpty();
		(await ResolveAsync(null)).ShouldBeNull();

		var published = await service.PublishAsync(first.Id, new() { ConcurrencyStamp = first.ConcurrencyStamp });
		published.Draft.ShouldBeNull();
		var revision = published.Published.ShouldNotBeNull();
		revision.Version.ShouldBe(1);
		var defaultDesign = await service.SetDefaultAsync(first.Id, new() { ConcurrencyStamp = published.ConcurrencyStamp });
		(await service.GetOptionsAsync(type)).ShouldHaveSingleItem().IsDefault.ShouldBeTrue();
		(await ResolveAsync(null)).ShouldBeNull();
		(await ResolveAsync(revision.Id)).ShouldNotBeNull().Id.ShouldBe(revision.Id);
		await Should.ThrowAsync<AbpDbConcurrencyException>(() => service.ArchiveAsync(first.Id, new() { ConcurrencyStamp = first.ConcurrencyStamp }));

		input.Id = first.Id;
		input.Name = "Next design";
		input.ConcurrencyStamp = defaultDesign.ConcurrencyStamp;
		var changed = await service.SaveDraftAsync(input);
		changed.DraftVersion.ShouldBe(2);
		(await service.GetOptionsAsync(type)).ShouldHaveSingleItem().Name.ShouldBe("First design");
		(await Should.ThrowAsync<BusinessException>(() => service.SaveDraftAsync(new()
		{
			CertificateType = type, Name = "FIRST DESIGN", Design = design
		}))).Code.ShouldBe("Students:Records:CertificateTemplateNameExists");
		var republished = await service.PublishAsync(first.Id, new() { ConcurrencyStamp = changed.ConcurrencyStamp });
		republished.PublishedVersion.ShouldBe(2);
		republished.Versions.Count.ShouldBe(2);
		(await service.GetVersionAsync(first.Id, revision.Id)).Name.ShouldBe("First design");
		(await Should.ThrowAsync<BusinessException>(() => ResolveAsync(revision.Id))).Code
			.ShouldBe("Students:Records:CertificateTemplateUnavailable");
		(await service.GetOptionsAsync(type)).ShouldHaveSingleItem().Name.ShouldBe("Next design");

		var lastRevisionId = republished.Published.ShouldNotBeNull().Id;
		using (_currentTenant.Change(Guid.NewGuid()))
		{
			(await Should.ThrowAsync<BusinessException>(() => ResolveAsync(lastRevisionId))).Code
				.ShouldBe("Students:Records:CertificateTemplateUnavailable");
		}
		var archived = await service.ArchiveAsync(first.Id, new() { ConcurrencyStamp = republished.ConcurrencyStamp });
		archived.IsArchived.ShouldBeTrue();
		archived.IsDefault.ShouldBeFalse();
		(await service.GetOptionsAsync(type)).ShouldBeEmpty();
		(await Should.ThrowAsync<BusinessException>(() => ResolveAsync(lastRevisionId))).Code
			.ShouldBe("Students:Records:CertificateTemplateUnavailable");
	});
}
