using System.Linq;
using ShikshaMitra.TenantSettings.InitialSetup;
using Volo.Abp.TenantManagement;

namespace ShikshaMitra.TenantSettings.SchoolIdentity;

internal static class InstituteBranding
{
    public static SchoolBrandingDto Read(Tenant tenant)
    {
        string Text(string key) => InitialSetupStatusReader.ReadTenantText(tenant, key).Trim();
        var locality = string.Join(", ", new[] { Text("City"), Text("State") }.Where(value => value.Length > 0));
        var postalAddress = string.Join(" ", new[] { locality, Text("PostalCode") }.Where(value => value.Length > 0));
        var name = Text("InstituteName");
        return new()
        {
            SchoolName = name.Length > 0 ? name : tenant.Name,
            SchoolPhone = Text("ContactNumber"),
            SchoolEmail = Text("Email"),
            SchoolWebsite = Text("Website"),
            AddressLines = new[] { Text("Address1"), Text("Address2"), Text("Address3"), postalAddress, Text("Country") }
                .Where(value => value.Length > 0).ToArray()
        };
    }
}
