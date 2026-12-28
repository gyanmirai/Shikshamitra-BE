using System;
using System.Security.Cryptography;
using System.Text;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Students.Compliance;
using Shouldly;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore.Tests.Students;

public class StudentFieldProtection_Tests
{
	[Fact]
	public void Student_protection_is_randomized_tenant_and_field_bound_and_has_stable_keyed_lookup()
	{
		var lookup = Key();
		var firstKey = Key();
		var secondKey = Key();
		var school = Guid.NewGuid();
		var otherSchool = Guid.NewGuid();
		var old = new FieldProtection("Student", "1", lookup, id => id == 1 ? firstKey : secondKey);
		var next = new FieldProtection("Student", "2", lookup, id => id == 1 ? firstKey : secondKey);
		var raw = Encoding.UTF8.GetBytes("synthetic");
		var encrypted = old.Encrypt(school, "Identity.Aadhaar", raw);
		old.Encrypt(school, "Identity.Aadhaar", raw).ShouldNotBe(encrypted);
		next.Decrypt(school, "Identity.Aadhaar", encrypted).ShouldBe(raw);
		Should.Throw<CryptographicException>(() => next.Decrypt(otherSchool, "Identity.Aadhaar", encrypted));
		Should.Throw<CryptographicException>(() => next.Decrypt(school, "Family.Father.Aadhaar", encrypted));
		var fingerprint = old.Lookup(school, "Aadhaar", "synthetic");
		next.Lookup(school, "Aadhaar", "synthetic").ShouldBe(fingerprint);
		old.Lookup(otherSchool, "Aadhaar", "synthetic").ShouldNotBe(fingerprint);
		fingerprint.ShouldNotBe(Convert.ToHexString(SHA256.HashData(raw)));
		Should.Throw<InvalidOperationException>(() => new FieldProtection("Student", "1", lookup, _ => lookup));
	}

	[Fact]
	public void Masked_echo_preserves_only_the_matching_stored_identifier()
	{
		const string synthetic = "000000001234";
		var masked = StudentSensitiveValue.Mask(synthetic);
		masked.ShouldBe("********1234");
		StudentSensitiveValue.PreserveMasked(masked, synthetic).ShouldBe(synthetic);
		Should.Throw<Volo.Abp.BusinessException>(() => StudentSensitiveValue.PreserveMasked("********9999", synthetic));
		StudentSensitiveValue.PreserveMasked("new-value", synthetic).ShouldBe("new-value");
	}

	private static string Key() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
}
