using System;
using ShikshaMitra.Common.IdentityCards;
using SkiaSharp;
using Volo.Abp;

namespace ShikshaMitra.TenantSettings.SchoolIdentity;

internal static class SchoolNavigationLogo
{
	// The header is 40 CSS pixels. Version the representation separately from the print original.
	public const int Edge = 120;
	public const string Variant = ISchoolBrandingReader.NavigationVariant;

	public static byte[] Render(byte[] source, string type)
	{
		try
		{
			using var bitmap = IdentityCardRaster.DecodeBitmap(source, 2 * 1024 * 1024, 10000, 25_000_000);
			var scale = Math.Min(1, (double)Edge / Math.Max(bitmap.Width, bitmap.Height));
			var size = new SKSizeI(Math.Max(1, (int)Math.Round(bitmap.Width * scale)),
				Math.Max(1, (int)Math.Round(bitmap.Height * scale)));
			using var resized = bitmap.Resize(size, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
				?? throw new BusinessException(SchoolIdentityErrorCodes.ImageInvalid);
			using var oriented = IdentityCardPhotoOrientation.Apply(resized, source);
			using var image = SKImage.FromBitmap(oriented);
			var format = type == "image/png" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg;
			using var encoded = image.Encode(format, 92)
				?? throw new BusinessException(SchoolIdentityErrorCodes.ImageInvalid);
			return encoded.ToArray();
		}
		catch (BusinessException error) when (error.Code != SchoolIdentityErrorCodes.ImageInvalid)
		{
			throw new BusinessException(SchoolIdentityErrorCodes.ImageInvalid, innerException: error);
		}
	}
}
