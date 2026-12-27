using System;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;

namespace ShikshaMitra.Common.IdentityCards;

/// <summary>Measures card text with the fonts used to print it, including text that mixes Devanagari with other scripts.</summary>
internal sealed class IdentityCardTextFont : IDisposable
{
	private readonly SKFont _main;
	private readonly SKFont? _devanagari;
	private readonly string? _devanagariFamily;

	public IdentityCardTextFont(string family, SKFontStyle style, bool bold, float size, string text)
	{
		_main = Create(IdentityCardPdfFonts.Resolve(family, style, bold, devanagari: false), size);
		Family = IdentityCardPdfFonts.Register(_main.Typeface);
		if (!text.Any(IsDevanagariLetter)) return;
		var devanagari = IdentityCardPdfFonts.Resolve(family, style, bold, devanagari: true);
		if (devanagari.FamilyName == Family)
		{
			// The chosen font is installed, so the printer handles every script with it.
			devanagari.Dispose();
			return;
		}
		_devanagari = Create(devanagari, size);
		_devanagariFamily = IdentityCardPdfFonts.Register(devanagari);
	}

	public string Family { get; }
	public SKFontMetrics Metrics => _main.Metrics;

	public float Size
	{
		get => _main.Size;
		set
		{
			_main.Size = value;
			if (_devanagari != null) _devanagari.Size = value;
		}
	}

	public float MeasureText(string text) =>
		Split(text).Sum(run => (run.Family == Family ? _main : _devanagari!).MeasureText(run.Text));

	public IEnumerable<(string Family, string Text)> Split(string text)
	{
		if (_devanagari == null)
		{
			yield return (Family, text);
			yield break;
		}

		var start = 0;
		var usesDevanagari = false;
		for (var index = 0; index < text.Length; index++)
		{
			// Digits, spaces and marks found in both fonts stay with the text before them.
			var next = IsDevanagariLetter(text[index]) || usesDevanagari &&
				(_devanagari.Typeface.ContainsGlyph(text[index]) || !_main.Typeface.ContainsGlyph(text[index]));
			if (next == usesDevanagari) continue;
			if (index > start) yield return (usesDevanagari ? _devanagariFamily! : Family, text[start..index]);
			start = index;
			usesDevanagari = next;
		}
		if (start < text.Length) yield return (usesDevanagari ? _devanagariFamily! : Family, text[start..]);
	}

	public void Dispose()
	{
		Dispose(_main);
		if (_devanagari != null) Dispose(_devanagari);
	}

	// Hinted widths are rounded to whole pixels, so they do not match the printed text.
	private static SKFont Create(SKTypeface typeface, float size) =>
		new(typeface, size) { Subpixel = true, LinearMetrics = true, Hinting = SKFontHinting.None };

	// The danda marks (U+0964 and U+0965) are shared with Gujarati text.
	private static bool IsDevanagariLetter(char value) => value is >= '\u0900' and <= '\u097F' and not ('\u0964' or '\u0965');

	private static void Dispose(SKFont font)
	{
		var typeface = font.Typeface;
		font.Dispose();
		typeface.Dispose();
	}
}
