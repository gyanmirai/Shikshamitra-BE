using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Students.StudentRecords;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Data;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Uow;
using CertificatePermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.Records_Certificates;
using TemplatePermissions = ShikshaMitra.Constants.Permissions.ShikshaMitraSubmodulePermissions.Students.Records_CertificateTemplates;

namespace ShikshaMitra.Students.Records;

[RemoteService(false)]
[Authorize]
public class StudentCertificateDesignTemplateAppService(
	IRepository<StudentCertificateDesignTemplate, Guid> templates,
	IRepository<StudentCertificateDesignRevision, Guid> revisions,
	StudentRecordsAccessService access) : ApplicationService, IStudentCertificateDesignTemplateAppService
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	public Task<List<StudentCertificateDesignTemplateSummaryDto>> GetListAsync(StudentCertificateType certificateType) => ReadAsync(TemplatePermissions.View, async () =>
	{
		EnsureType(certificateType);
		var rows = await TemplateQueryAsync();
		return await AsyncExecuter.ToListAsync(rows.Where(row => row.CertificateType == certificateType)
			.OrderBy(row => row.IsArchived).ThenByDescending(row => row.IsDefault).ThenBy(row => row.Name)
			.Select(row => new StudentCertificateDesignTemplateSummaryDto
			{
				Id = row.Id, CertificateType = row.CertificateType, Name = row.Name, ConcurrencyStamp = row.ConcurrencyStamp,
				IsDefault = row.IsDefault, IsArchived = row.IsArchived, PublishedVersion = row.PublishedVersion,
				DraftVersion = row.DraftId.HasValue ? (row.PublishedVersion ?? 0) + 1 : null
			}));
	});

	public Task<StudentCertificateDesignTemplateDto> GetAsync(Guid id) =>
		ReadAsync(TemplatePermissions.View, async () => await DetailAsync(await GetTemplateAsync(id)));

	public Task<StudentCertificateDesignRevisionDto> GetVersionAsync(Guid id, Guid revisionId) => ReadAsync(TemplatePermissions.View, async () =>
	{
		var template = await GetTemplateAsync(id);
		var rows = await RevisionQueryAsync();
		var revision = await AsyncExecuter.FirstOrDefaultAsync(rows.Where(row => row.TemplateId == template.Id && row.Id == revisionId));
		return MapRevision(revision ?? throw Unavailable());
	});

	public Task<List<StudentCertificateDesignOptionDto>> GetOptionsAsync(StudentCertificateType certificateType) => ReadAsync(CertificatePermissions.View, async () =>
	{
		EnsureType(certificateType);
		var current = await PublishedQueryAsync(certificateType);
		return await AsyncExecuter.ToListAsync(current.OrderByDescending(row => row.Template.IsDefault).ThenBy(row => row.Revision.Name)
			.Select(row => new StudentCertificateDesignOptionDto
			{
				RevisionId = row.Revision.Id, Name = row.Revision.Name, IsDefault = row.Template.IsDefault
			}));
	});

	public async Task<StudentCertificateDesignDto> GetStarterAsync(StudentCertificateType certificateType)
	{
		await EnsureViewAsync();
		EnsureType(certificateType);
		return StudentCertificateDesign.Starter(certificateType);
	}

	public async Task<string[]> GetPlaceholdersAsync(StudentCertificateType certificateType)
	{
		await EnsureViewAsync();
		EnsureType(certificateType);
		return StudentCertificateDesign.Placeholders(certificateType);
	}

	public async Task<StudentCertificateDesignPreviewResultDto> PreviewAsync(StudentCertificateDesignPreviewDto input)
	{
		await EnsureViewAsync();
		EnsureType(input.CertificateType);
		return new() { PdfBase64 = Convert.ToBase64String(StudentCertificateDesign.RenderSample(input.Design, input.CertificateType)) };
	}

	public async Task<StudentCertificateDesignTemplateDto> SaveDraftAsync(SaveStudentCertificateDesignTemplateDto input)
	{
		await EnsureManageAsync();
		EnsureType(input.CertificateType);
		var name = input.Name?.Trim();
		if (string.IsNullOrEmpty(name) || name.Length > StudentCertificateDesignTemplate.MaxNameLength || name.Any(char.IsControl))
			throw new BusinessException("Students:Records:CertificateTemplateInvalid");
		StudentCertificateDesign.Validate(input.Design, input.CertificateType);
		var designJson = JsonSerializer.Serialize(input.Design, JsonOptions);
		var normalizedName = name.ToUpperInvariant();

		return await WriteAsync(async () =>
		{
			var template = input.Id.HasValue ? await GetTemplateAsync(input.Id.Value) : null;
			if (template != null)
			{
				EnsureStamp(template, input.ConcurrencyStamp);
				if (template.CertificateType != input.CertificateType)
					throw new BusinessException("Students:Records:CertificateTemplateInvalid");
			}
			var rows = await TemplateQueryAsync();
			if (await AsyncExecuter.AnyAsync(rows.Where(row => row.CertificateType == input.CertificateType &&
				row.NormalizedName == normalizedName && row.Id != input.Id)))
				throw new BusinessException("Students:Records:CertificateTemplateNameExists");
			// A pending rename does not release the name still shown to certificate issuers.
			var published = await PublishedQueryAsync(input.CertificateType);
			var publishedNames = await AsyncExecuter.ToListAsync(published.Where(row => row.Template.Id != input.Id)
				.Select(row => row.Revision.Name));
			if (publishedNames.Any(publishedName => publishedName.ToUpperInvariant() == normalizedName))
				throw new BusinessException("Students:Records:CertificateTemplateNameExists");
			if (template == null)
			{
				template = new(GuidGenerator.Create(), TenantId(), input.CertificateType, GuidGenerator.Create(), name, designJson);
				await templates.InsertAsync(template, autoSave: true);
			}
			else
			{
				template.SaveDraft(GuidGenerator.Create(), name, designJson);
				await templates.UpdateAsync(template, autoSave: true);
			}
			return template;
		});
	}

	public async Task<StudentCertificateDesignTemplateDto> PublishAsync(Guid id, StudentCertificateDesignTemplateActionDto input)
	{
		await EnsureManageAsync();
		return await WriteAsync(async () =>
		{
			var template = await GetTemplateAsync(id);
			EnsureStamp(template, input.ConcurrencyStamp);
			var revision = template.Publish();
			StudentCertificateDesign.RenderSample(ReadDesign(revision.DesignJson), template.CertificateType);
			await revisions.InsertAsync(revision);
			await templates.UpdateAsync(template, autoSave: true);
			return template;
		});
	}

	public async Task<StudentCertificateDesignTemplateDto> SetDefaultAsync(Guid id, StudentCertificateDesignTemplateActionDto input)
	{
		await EnsureManageAsync();
		return await WriteAsync(async () =>
		{
			var template = await GetTemplateAsync(id);
			EnsureStamp(template, input.ConcurrencyStamp);
			if (template.IsDefault) return template;

			var rows = await TemplateQueryAsync();
			var prior = await AsyncExecuter.FirstOrDefaultAsync(rows.Where(row => row.CertificateType == template.CertificateType && row.IsDefault));
			if (prior != null)
			{
				prior.ClearDefault();
				await templates.UpdateAsync(prior, autoSave: true);
			}
			template.SetDefault();
			await templates.UpdateAsync(template, autoSave: true);
			return template;
		});
	}

	public async Task<StudentCertificateDesignTemplateDto> ArchiveAsync(Guid id, StudentCertificateDesignTemplateActionDto input)
	{
		await EnsureManageAsync();
		return await WriteAsync(async () =>
		{
			var template = await GetTemplateAsync(id);
			EnsureStamp(template, input.ConcurrencyStamp);
			template.Archive();
			await templates.UpdateAsync(template, autoSave: true);
			return template;
		});
	}

	// Called within the existing student-scoped issuance unit of work, after its own permission checks.
	internal async Task<StudentCertificateDesignRevisionDto?> ResolveForIssuanceAsync(StudentCertificateType type, Guid? templateRevisionId)
	{
		if (!templateRevisionId.HasValue) return null;
		var current = await PublishedQueryAsync(type);
		var revision = await AsyncExecuter.FirstOrDefaultAsync(current.Where(row => row.Revision.Id == templateRevisionId.Value)
			.Select(row => row.Revision));
		return MapRevision(revision ?? throw Unavailable());
	}

	private async Task<IQueryable<PublishedDesign>> PublishedQueryAsync(StudentCertificateType type)
	{
		var templateRows = await TemplateQueryAsync();
		var revisionRows = await RevisionQueryAsync();
		return from template in templateRows
			where template.CertificateType == type && !template.IsArchived
			join revision in revisionRows on template.PublishedRevisionId equals (Guid?)revision.Id
			where revision.TemplateId == template.Id
			select new PublishedDesign { Template = template, Revision = revision };
	}

	private async Task<StudentCertificateDesignTemplateDto> DetailAsync(StudentCertificateDesignTemplate template)
	{
		var rows = (await RevisionQueryAsync()).Where(row => row.TemplateId == template.Id);
		var versions = await AsyncExecuter.ToListAsync(rows.OrderByDescending(row => row.Version)
			.Select(row => new StudentCertificateDesignVersionDto
			{
				Id = row.Id, Version = row.Version, Name = row.Name, PublishedAt = row.CreationTime
			}));
		var published = template.PublishedRevisionId.HasValue
			? await AsyncExecuter.FirstOrDefaultAsync(rows.Where(row => row.Id == template.PublishedRevisionId.Value))
			: null;
		return new()
		{
			Id = template.Id, Name = template.Name, CertificateType = template.CertificateType, ConcurrencyStamp = template.ConcurrencyStamp,
			IsDefault = template.IsDefault, IsArchived = template.IsArchived, PublishedVersion = template.PublishedVersion,
			DraftVersion = template.DraftId.HasValue ? (template.PublishedVersion ?? 0) + 1 : null,
			Draft = template.DraftId.HasValue && template.DraftDesignJson != null ? new()
			{
				Id = template.DraftId.Value, Version = (template.PublishedVersion ?? 0) + 1, Name = template.Name, Design = ReadDesign(template.DraftDesignJson)
			} : null,
			Published = published == null ? null : MapRevision(published),
			Versions = versions
		};
	}

	private async Task<T> ReadAsync<T>(string permission, Func<Task<T>> read)
	{
		await AuthorizationService.CheckAsync(permission);
		using var work = UnitOfWorkManager.Begin(isTransactional: false);
		await access.EnsureActiveActorAsync();
		var result = await read();
		await work.CompleteAsync();
		return result;
	}

	private async Task<StudentCertificateDesignTemplateDto> WriteAsync(Func<Task<StudentCertificateDesignTemplate>> action)
	{
		try
		{
			using var work = UnitOfWorkManager.Begin(new AbpUnitOfWorkOptions
			{
				IsTransactional = true, IsolationLevel = IsolationLevel.Serializable
			}, requiresNew: true);
			var template = await action();
			var result = await DetailAsync(template);
			await work.CompleteAsync();
			return result;
		}
		catch (Exception exception) when (IsSerializationConflict(exception))
		{
			throw new AbpDbConcurrencyException("The certificate template catalogue changed. Reload before saving.", exception);
		}
	}

	private async Task<StudentCertificateDesignTemplate> GetTemplateAsync(Guid id) =>
		await AsyncExecuter.FirstOrDefaultAsync((await TemplateQueryAsync()).Where(row => row.Id == id)) ?? throw Unavailable();

	private async Task<IQueryable<StudentCertificateDesignTemplate>> TemplateQueryAsync()
	{
		var tenantId = TenantId();
		return (await templates.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
	}

	private async Task<IQueryable<StudentCertificateDesignRevision>> RevisionQueryAsync()
	{
		var tenantId = TenantId();
		return (await revisions.GetQueryableAsync()).Where(row => row.TenantId == tenantId);
	}

	private async Task EnsureViewAsync()
	{
		await AuthorizationService.CheckAsync(TemplatePermissions.View);
		await access.EnsureActiveActorAsync();
	}

	private async Task EnsureManageAsync()
	{
		await AuthorizationService.CheckAsync(TemplatePermissions.Add);
		await EnsureViewAsync();
	}

	private Guid TenantId() => CurrentTenant.Id ?? throw new BusinessException("Students:Records:TenantRequired");

	private static void EnsureType(StudentCertificateType certificateType)
	{
		if (!Enum.IsDefined(certificateType)) throw new BusinessException("Students:Records:UnsupportedCertificateType");
	}

	private static void EnsureStamp(StudentCertificateDesignTemplate template, string? stamp)
	{
		if (stamp != template.ConcurrencyStamp)
			throw new AbpDbConcurrencyException("The certificate template changed. Reload before saving.");
	}

	private static BusinessException Unavailable() => new("Students:Records:CertificateTemplateUnavailable");

	private static StudentCertificateDesignRevisionDto MapRevision(StudentCertificateDesignRevision revision) => new()
	{
		Id = revision.Id, Version = revision.Version, Name = revision.Name, PublishedAt = revision.CreationTime,
		Design = ReadDesign(revision.DesignJson)
	};

	private static StudentCertificateDesignDto ReadDesign(string json) =>
		JsonSerializer.Deserialize<StudentCertificateDesignDto>(json, JsonOptions)
		?? throw new BusinessException("Students:Records:CertificateDesignInvalid");

	private static bool IsSerializationConflict(Exception exception)
	{
		for (var cause = exception; cause != null; cause = cause.InnerException)
			if (cause is DbException { SqlState: "40001" or "40P01" or "23505" }) return true;
		return false;
	}

	private sealed class PublishedDesign
	{
		public StudentCertificateDesignTemplate Template { get; init; } = null!;
		public StudentCertificateDesignRevision Revision { get; init; } = null!;
	}
}
