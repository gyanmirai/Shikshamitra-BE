using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Common.Files;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.Domain.Finance.Accounts.Settings;
using ShikshaMitra.Finance.Accounts.Settings.Dtos;
using Volo.Abp;
using Volo.Abp.BlobStoring;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Accounts.Settings;

// Separate from the generic file API. Only bank-account operations access this container.
[BlobContainerName(IBankAccountDocumentContentStore.ContainerName)]
public sealed class BankAccountDocumentContainer { }

public partial class BankAccountAppService
{
	private static readonly Dictionary<string, string> DocumentTypes = new(StringComparer.OrdinalIgnoreCase)
	{
		[".pdf"] = "application/pdf",
		[".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
		[".png"] = "image/png",
		[".jpg"] = "image/jpeg",
		[".jpeg"] = "image/jpeg"
	};

	private IBlobContainer<BankAccountDocumentContainer> DocumentBlobs =>
		LazyServiceProvider.LazyGetRequiredService<IBlobContainer<BankAccountDocumentContainer>>();

	private IBankAccountDocumentContentStore DocumentContentStore =>
		LazyServiceProvider.LazyGetRequiredService<IBankAccountDocumentContentStore>();
	private static string DocumentKey(Guid id) => IBankAccountDocumentContentStore.ContentKey(id);
	private static string DocumentInfoKey(Guid id) => DocumentKey(id) + ".json";

	private static void ValidateDocument(BankAccountDocumentUpload? document)
	{
		if (document == null) return;
		var name = document.FileName;
		if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.Contains('/') ||
			name.Contains('\\') || name.Any(char.IsControl) ||
			document.Content == null || document.Content.Length is < 4 or > 5 * 1024 * 1024 ||
			!DocumentTypes.ContainsKey(Path.GetExtension(name)))
			throw new UserFriendlyException("Select a PDF, DOCX, PNG or JPG/JPEG document up to 5 MB.");

		try
		{
			FileValidationService.ValidateDocumentFileSignature(document.Content, Path.GetExtension(name).ToLowerInvariant());
		}
		catch (BusinessException)
		{
			throw new UserFriendlyException("The document content does not match its file type.");
		}
	}

	private async Task<BankAccountDocumentInfo?> SaveDocumentAsync(Guid id, BankAccountDocumentUpload? document, bool remove, bool isNew = false)
	{
		// The database blob provider participates in the account settings unit of work.
		if (document != null)
		{
			var info = new BankAccountDocumentInfo(document.FileName,
				DocumentTypes[Path.GetExtension(document.FileName)], document.Content.LongLength);
			if (isNew || !await DocumentContentStore.TryReplaceAsync(id, document.Content))
				await DocumentBlobs.SaveAsync(DocumentKey(id), document.Content, overrideExisting: true);
			await DocumentBlobs.SaveAsync(DocumentInfoKey(id), JsonSerializer.SerializeToUtf8Bytes(info), overrideExisting: true);
			return info;
		}
		else if (remove)
		{
			if (!await DocumentContentStore.TryRemoveAsync(id))
				await DocumentBlobs.DeleteAsync(DocumentKey(id));
			await DocumentBlobs.DeleteAsync(DocumentInfoKey(id));
		}
		return null;
	}

	private async Task<BankAccountDocumentInfo?> ReadDocumentInfoAsync(Guid id)
	{
		using var stream = await DocumentBlobs.GetOrNullAsync(DocumentInfoKey(id));
		return stream == null ? null : await JsonSerializer.DeserializeAsync<BankAccountDocumentInfo>(stream);
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.View)]
	public async Task<BankAccountDocumentResponse> GetDocumentInfoAsync(Guid id)
	{
		await EnsureDocumentScopeAsync(id);
		return new BankAccountDocumentResponse(await ReadDocumentInfoAsync(id));
	}

	[Authorize(ShikshaMitraSubmodulePermissions.Finance.Accounts_Settings_BankAccount.View)]
	[UnitOfWork(isTransactional: true, isolationLevel: IsolationLevel.Serializable)]
	public async Task<FileDownloadResult> DownloadDocumentAsync(Guid id)
	{
		await EnsureDocumentScopeAsync(id);
		var info = await ReadDocumentInfoAsync(id) ?? throw new UserFriendlyException("No document is attached to this bank account.");
		using var stream = await DocumentBlobs.GetOrNullAsync(DocumentKey(id))
			?? throw new UserFriendlyException("The bank account document is unavailable.");
		using var buffer = new MemoryStream();
		await stream.CopyToAsync(buffer);
		return new FileDownloadResult(buffer.ToArray(), info.ContentType, info.FileName);
	}
}
