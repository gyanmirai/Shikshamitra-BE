using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Volo.Abp.BlobStoring;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;

namespace ShikshaMitra.Communication;

[BlobContainerName("school-schedule-files")]
public sealed class SchoolScheduleFileContainer { }

public class SchoolScheduleFiles(IBlobContainer<SchoolScheduleFileContainer> blobs, IDataProtectionProvider dataProtection,
	IGuidGenerator guids) : ITransientDependency
{
	private sealed record FileGrant(Guid Scope, Guid? Tenant, Guid Id, string Name, string ContentType, long Size);
	private readonly IDataProtector _tokens = dataProtection.CreateProtector("SchoolScheduleAttachment.v1");
	private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
	{
		[".pdf"] = "application/pdf", [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg",
		[".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
		[".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
		[".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation"
	};

	internal async Task<SchoolScheduleAttachment> UploadAsync(Guid scope, Guid? tenant, string proposedName, long size, Stream content)
	{
		var name = Path.GetFileName(proposedName);
		if (name.Length is < 1 or > 180 || name.Any(char.IsControl) || size is < 1 or > 5 * 1024 * 1024 ||
			!ContentTypes.TryGetValue(Path.GetExtension(name), out var type))
			throw SchoolScheduleRecurrence.Invalid("Upload a PDF, supported Office document, or PNG/JPG of up to 5 MB.");
		var id = guids.Create();
		await blobs.SaveAsync(id.ToString("N"), content);
		return Encode(new FileGrant(scope, tenant, id, name, type, size));
	}

	internal List<SchoolScheduleAttachment> Validate(Guid scope, Guid? tenant, List<SchoolScheduleAttachment> attachments, Guid? target = null)
	{
		if (attachments.Count > 5 || attachments.Select(item => item.Id).Distinct().Count() != attachments.Count)
			throw SchoolScheduleRecurrence.Invalid("Use up to five different attachments.");
		return attachments.Select(item =>
		{
			var grant = Decode(scope, tenant, item);
			return target is { } id ? Encode(grant with { Scope = id }) : Encode(grant);
		}).ToList();
	}

	internal async Task<(SchoolScheduleAttachment Attachment, Stream Content)> OpenAsync(Guid scope, Guid? tenant, SchoolScheduleAttachment attachment)
	{
		var grant = Decode(scope, tenant, attachment);
		return (attachment with { Token = null }, await blobs.GetAsync(grant.Id.ToString("N")));
	}

	private FileGrant Decode(Guid scope, Guid? tenant, SchoolScheduleAttachment item)
	{
		try
		{
			if (item.Token is { Length: < 2500 } && JsonSerializer.Deserialize<FileGrant>(_tokens.Unprotect(item.Token)) is { } grant &&
				grant.Scope == scope && grant.Tenant == tenant && grant.Id == item.Id) return grant;
		}
		catch (Exception exception) when (exception is CryptographicException or JsonException) { }
		throw SchoolScheduleRecurrence.Invalid("A file could not be verified for this schedule. Upload it again.");
	}

	private SchoolScheduleAttachment Encode(FileGrant grant) => new(grant.Id, grant.Name, grant.ContentType, grant.Size,
		_tokens.Protect(JsonSerializer.Serialize(grant)));
}
