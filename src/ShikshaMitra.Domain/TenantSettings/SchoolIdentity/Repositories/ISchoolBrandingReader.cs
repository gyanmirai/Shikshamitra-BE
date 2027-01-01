using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.TenantSettings.SchoolIdentity;

public sealed record SchoolBrandingAssets(SchoolIdentityAsset? Logo, SchoolIdentityAsset? Banner);

public interface ISchoolBrandingReader
{
	Task<SchoolBrandingAssets> ReadAsync(CancellationToken cancellationToken);
}
