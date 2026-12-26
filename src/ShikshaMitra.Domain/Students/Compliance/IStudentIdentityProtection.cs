using System;

namespace ShikshaMitra.Students.Compliance;

public interface IStudentIdentityProtection
{
	string ProtectAadhaar(Guid? tenantId, string digits);
	string AadhaarLookup(Guid? tenantId, string digits);
	string SnapshotLookup(Guid? tenantId, string canonicalJson);
}
