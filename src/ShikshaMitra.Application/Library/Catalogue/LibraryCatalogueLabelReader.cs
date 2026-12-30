using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Library.Books;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Library.Catalogue;

public class LibraryCatalogueLabelReader(LibraryCatalogueConfigurationReader configurations) : ITransientDependency
{
	public async Task<LibraryCatalogueLabels> ReadAsync() => new(await configurations.ReadAsync());
}

public sealed class LibraryCatalogueLabels(LibraryCatalogueDefinition definition)
{
	private readonly Dictionary<string, string> _languages = definition.Languages.ToDictionary(choice => choice.Code, choice => choice.Label, StringComparer.Ordinal);
	private readonly Dictionary<string, string> _materials = definition.Materials.ToDictionary(choice => choice.Code, choice => choice.Label, StringComparer.Ordinal);

	public string? LanguageCode(Book book) => book.LanguageCode ?? LibraryCatalogueRules.LegacyCode(book.Language);
	public string? LanguageLabel(Book book) => LanguageLabel(LanguageCode(book), book.Language);
	public string? MaterialLabel(Book book) => MaterialLabel(book.MaterialCode);

	public void ApplyTo(BookDto book)
	{
		var language = (Language?)book.Language;
		book.LanguageCode ??= LibraryCatalogueRules.LegacyCode(language);
		book.LanguageLabel = LanguageLabel(book.LanguageCode, language);
		book.MaterialLabel = MaterialLabel(book.MaterialCode);
	}

	private string? LanguageLabel(string? code, Language? language) =>
		code == null ? language?.ToString() : _languages.GetValueOrDefault(code, code);

	private string? MaterialLabel(string? code) => code == null ? null : _materials.GetValueOrDefault(code, code);
}
