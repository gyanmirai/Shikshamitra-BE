using System;
using System.Security.Cryptography;
using System.Text;
using ShikshaMitra.Employees;
using Shouldly;
using Xunit;

namespace ShikshaMitra.HR.Employees;

public class EmployeeFieldProtection_Tests
{
	[Fact]
	public void Independent_hosts_read_each_others_writes_across_key_rotation()
	{
		var tenant = Guid.NewGuid();
		var lookup = Key();
		var key1 = Key();
		var key2 = Key();
		var first = new EmployeeFieldProtection("1", lookup, id => id == 1 ? key1 : key2);
		var second = new EmployeeFieldProtection("2", lookup, id => id == 1 ? key1 : key2);
		var clear = Encoding.UTF8.GetBytes("synthetic");
		var previous = first.Encrypt(tenant, "test", clear);
		var next = second.Encrypt(tenant, "test", clear);
		second.Decrypt(tenant, "test", previous).ShouldBe(clear);
		first.Decrypt(tenant, "test", next).ShouldBe(clear);
		var index = first.Lookup(tenant, "test", "synthetic");
		second.Lookup(tenant, "test", "synthetic").ShouldBe(index);
		second.Lookup(Guid.NewGuid(), "test", "synthetic").ShouldNotBe(index);
		var missing = new EmployeeFieldProtection("2", lookup, id => id == 2 ? key2 : null);
		Should.Throw<InvalidOperationException>(() => missing.Decrypt(tenant, "test", previous));
	}

	[Fact]
	public void Missing_invalid_or_reused_keys_fail_closed()
	{
		var key = Key();
		Should.Throw<InvalidOperationException>(() => new EmployeeFieldProtection("1", null, _ => key));
		Should.Throw<InvalidOperationException>(() => new EmployeeFieldProtection(null, key, _ => Key()));
		Should.Throw<InvalidOperationException>(() => new EmployeeFieldProtection("1", key, _ => null));
		Should.Throw<InvalidOperationException>(() => new EmployeeFieldProtection("1", key, _ => "short"));
		Should.Throw<InvalidOperationException>(() => new EmployeeFieldProtection("1", key, _ => key));
	}

	private static string Key() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
}
