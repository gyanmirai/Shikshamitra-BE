using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using ShikshaMitra.Common;
using ShikshaMitra.Common.IdentityCards;
using SkiaSharp;
using Volo.Abp;
using Volo.Abp.BlobStoring;
using Volo.Abp.Content;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;

namespace ShikshaMitra.Academic.Mobile;

public class LectureNoteEvidenceStore(IBlobContainer blobs) : ITransientDependency
{
    public const int MaxBytes = 10 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> Types = new(StringComparer.Ordinal)
    {
        "ClassPhoto", "BoardWorkPhoto", "Worksheet", "StudentActivityImage", "PdfNotes", "BookPage", "Classwork"
    };

    public async Task<LectureNoteMaterialDto> UploadAsync(Guid tenant, Guid diary, Guid id, IRemoteStreamContent file, string type, string? caption)
    {
        if (!Types.Contains(type) || caption?.Length > 500)
            throw new UserFriendlyException("Choose a supported evidence type and a caption of up to 500 characters.");
        var name = Path.GetFileName((file.FileName ?? "").Replace('\\', '/'));
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var mime = extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".pdf" => "application/pdf",
            _ => throw new UserFriendlyException("Select a JPEG, PNG or PDF file.")
        };
        if (name.Length > 255 || !FileValidationService.IsMatchingDocumentContentType(extension, file.ContentType))
            throw new UserFriendlyException("The file type or name is invalid.");
        using var content = new MemoryStream();
        var stream = file.GetStream();
        var buffer = new byte[81920];
        int length;
        while ((length = await stream.ReadAsync(buffer)) > 0)
        {
            if (content.Length + length > MaxBytes)
                throw new UserFriendlyException("The file exceeds 10 MiB.");
            await content.WriteAsync(buffer.AsMemory(0, length));
        }
        var bytes = content.ToArray();
        FileValidationService.ValidateDocumentUpload(name, bytes, bytes.Length);
        var key = Key(tenant, diary, id);
        if (mime.StartsWith("image/", StringComparison.Ordinal))
        {
            using var bitmap = IdentityCardRaster.DecodeBitmap(bytes, MaxBytes, maxDimension: 8192, maxPixels: 28_000_000);
            using var oriented = IdentityCardPhotoOrientation.Apply(bitmap, bytes);
            using var image = SKImage.FromBitmap(oriented);
            using var cleaned = image.Encode(mime == "image/png" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 92)
                ?? throw new UserFriendlyException("The image could not be processed.");
            if (cleaned.Size > MaxBytes) throw new UserFriendlyException("Resize the image before uploading.");
            bytes = cleaned.ToArray();
            var scale = Math.Min(1.0, 240.0 / Math.Max(oriented.Width, oriented.Height));
            var previewSize = new SKImageInfo(Math.Max(1, (int)(oriented.Width * scale)), Math.Max(1, (int)(oriented.Height * scale)));
            using var preview = oriented.Resize(previewSize, new SKSamplingOptions(SKFilterMode.Linear))
                ?? throw new UserFriendlyException("The image preview could not be created.");
            using var previewImage = SKImage.FromBitmap(preview);
            using var previewBytes = previewImage.Encode(SKEncodedImageFormat.Png, 100)
                ?? throw new UserFriendlyException("The image preview could not be created.");
            await blobs.SaveAsync(key + "/thumbnail", previewBytes.ToArray());
        }
        await blobs.SaveAsync(key, bytes);
        return new(id, name, type, mime, bytes.Length, caption?.Trim());
    }

    public async Task<MobileFileDto> ReadFileAsync(Guid tenant, Guid diary, LectureNoteMaterialDto file, bool thumbnail = false)
    {
        if (thumbnail && !file.ContentType.StartsWith("image/", StringComparison.Ordinal))
            throw new EntityNotFoundException(typeof(LectureNoteMaterialDto), file.Id);
        var key = Key(tenant, diary, file.Id) + (thumbnail ? "/thumbnail" : "");
        var bytes = await blobs.GetAllBytesOrNullAsync(key)
            ?? throw new EntityNotFoundException(typeof(LectureNoteMaterialDto), file.Id);
        return thumbnail ? new(bytes, "thumbnail.png", "image/png") : new(bytes, file.Name, file.ContentType);
    }

    public async Task DeleteAsync(Guid tenant, Guid diary, Guid id)
    {
        var key = Key(tenant, diary, id);
        await blobs.DeleteAsync(key + "/thumbnail");
        await blobs.DeleteAsync(key);
    }

    public static string Serialize(List<LectureNoteMaterialDto> files) => JsonSerializer.Serialize(files, JsonOptions);
    public static List<LectureNoteMaterialDto> Read(string? json) =>
        json == null ? [] : JsonSerializer.Deserialize<List<LectureNoteMaterialDto>>(json, JsonOptions)!;

    private static string Key(Guid tenant, Guid diary, Guid file) => $"lecture-note-evidence/{tenant:N}/{diary:N}/{file:N}";
}
