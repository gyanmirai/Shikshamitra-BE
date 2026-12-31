using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Library.Catalogue;
using ShikshaMitra.Library.Setting.GeneralSetting.BookCategory;
using ShikshaMitra.Library.Setting.Sections;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;

namespace ShikshaMitra.Library.Books;

public sealed class EfCoreLibraryInventoryQuery(IDbContextProvider<ShikshaMitraDbContext> contexts, ICurrentTenant tenant)
	: ILibraryInventoryQuery, ITransientDependency
{
	public Task<IQueryable<Book>> GetBooksAsync() => SchoolQueryAsync<Book>();
	public Task<IQueryable<BookCopy>> GetCopiesAsync() => SchoolQueryAsync<BookCopy>();
	public Task<IQueryable<BookCategory>> GetCategoriesAsync() => SchoolQueryAsync<BookCategory>();
	public Task<IQueryable<LibrarySection>> GetSectionsAsync() => SchoolQueryAsync<LibrarySection>();
	public async Task<LibraryCatalogueConfiguration?> FindCatalogueConfigurationAsync() =>
		await (await SchoolQueryAsync<LibraryCatalogueConfiguration>()).SingleOrDefaultAsync();

	private async Task<IQueryable<TEntity>> SchoolQueryAsync<TEntity>() where TEntity : class, IMultiTenant
	{
		var school = tenant.Id;
		var context = await contexts.GetDbContextAsync();
		return context.Set<TEntity>().AsNoTracking().Where(row => row.TenantId == school);
	}
}
