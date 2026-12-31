using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Library.Catalogue;
using ShikshaMitra.Library.Setting.GeneralSetting.BookCategory;
using ShikshaMitra.Library.Setting.Sections;

namespace ShikshaMitra.Library.Books;

/// <summary>School stock projections for callers that have checked the current Library action and scope.</summary>
public interface ILibraryInventoryQuery
{
	Task<IQueryable<Book>> GetBooksAsync();
	Task<IQueryable<BookCopy>> GetCopiesAsync();
	Task<IQueryable<BookCategory>> GetCategoriesAsync();
	Task<IQueryable<LibrarySection>> GetSectionsAsync();
	Task<LibraryCatalogueConfiguration?> FindCatalogueConfigurationAsync();
}
