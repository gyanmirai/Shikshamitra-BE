using System.Threading;
using System.Threading.Tasks;

namespace ShikshaMitra.TenantSettings.SchoolIdentity;

public sealed record SchoolBrandingAssets(SchoolIdentityAsset? Logo, SchoolIdentityAsset? Banner);

public interface ISchoolBrandingReader
{
	const string NavigationVariant = "-nav120-v1";

	Task<SchoolBrandingAssets> ReadAsync(CancellationToken cancellationToken, bool logoOnly = false);
	Task<byte[]> ReadLogoContentAsync(SchoolIdentityAsset logo, CancellationToken cancellationToken);
}
