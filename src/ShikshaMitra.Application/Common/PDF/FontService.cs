using QuestPDF.Drawing;
using ShikshaMitra.Common.PDF;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Common;

public class FontService(PdfRemoteAssetReader assets) : IFontService, IScopedDependency
{
	private readonly HashSet<string> _loadedFonts = new();

	public Task LoadFontAsync(string uri, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(uri))
		{
			return Task.CompletedTask;
		}

		return !Uri.TryCreate(uri, UriKind.Absolute, out var fontUri)
			? Task.CompletedTask
			: LoadFontAsync(fontUri, cancellationToken);
	}

	public async Task LoadFontAsync(Uri uri, CancellationToken cancellationToken)
	{
		if (_loadedFonts.Contains(uri.AbsoluteUri))
		{
			return;
		}

		var bytes = await assets.ReadAsync(uri.OriginalString, cancellationToken);
		using var stream = new MemoryStream(bytes, writable: false);
		FontManager.RegisterFontFromStream(stream);
		_loadedFonts.Add(uri.AbsoluteUri);
	}
}
