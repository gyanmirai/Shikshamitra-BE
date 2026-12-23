using System;
using System.Threading.Tasks;
using ShikshaMitra.Common.Files;
using ShikshaMitra.HR;
using SkiaSharp;
using Volo.Abp;

namespace ShikshaMitra.Application.HR.Calendar.Events;

internal static class EventPoster
{
	internal static async Task ValidateAsync(IFileStorageAppService fileStorage, string? poster)
	{
		if (string.IsNullOrEmpty(poster)) return;
		const string prefix = "/api/files/";
		if (!poster.StartsWith(prefix, StringComparison.Ordinal))
			throw new BusinessException(HRErrorCodes.EventPosterInvalid);

		string name = poster[prefix.Length..];
		if (name.Length < 34 || name[32] != '.' || !Guid.TryParseExact(name[..32], "N", out _) ||
			name[33..].ToLowerInvariant() is not ("png" or "jpg" or "jpeg" or "pdf"))
			throw new BusinessException(HRErrorCodes.EventPosterInvalid);
		var file = await fileStorage.GetAsync(name);
		if (file.Content.Length is 0 or > 5 * 1024 * 1024)
			throw new BusinessException(HRErrorCodes.EventPosterInvalid);
		if (file.ContentType == "application/pdf" && file.Content.AsSpan().StartsWith("%PDF-"u8)) return;
		if (file.ContentType is not ("image/jpeg" or "image/png"))
			throw new BusinessException(HRErrorCodes.EventPosterInvalid);

		using var data = SKData.CreateCopy(file.Content);
		using var codec = SKCodec.Create(data);
		if (codec == null || codec.EncodedFormat != (file.ContentType == "image/png" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg)
			|| (long)codec.Info.Width * codec.Info.Height > 16_000_000)
			throw new BusinessException(HRErrorCodes.EventPosterInvalid);
		using var bitmap = new SKBitmap(codec.Info.Width, codec.Info.Height);
		if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
			throw new BusinessException(HRErrorCodes.EventPosterInvalid);
	}
}
