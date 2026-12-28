using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Controllers;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Xunit;

namespace ShikshaMitra.MultiTenancy;

[Collection(ApiTestCollection.Name)]
public class LastSignInWriter_Tests(ShikshaMitraApiTestFactory factory)
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Only_committed_sign_ins_for_the_account_advance_its_timestamp(bool schoolLogin)
	{
		using var scope = factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		var units = services.GetRequiredService<IUnitOfWorkManager>();
		var tenant = services.GetRequiredService<ICurrentTenant>();
		Guid? school = schoolLogin ? Guid.Parse(TestAuthHandler.TestTenantId) : null;
		using var current = tenant.Change(school);
		var users = services.GetRequiredService<IdentityUserManager>();
		var writer = services.GetRequiredService<LastSignInWriter>();
		var id = Guid.NewGuid();
		var name = $"signin{id:N}";
		using (var create = units.Begin(requiresNew: true))
		{
			var account = new IdentityUser(id, name, $"{name}@example.test", school);
			(await users.CreateAsync(account)).Succeeded.ShouldBeTrue();
			await create.CompleteAsync();
		}

		var time = new DateTimeOffset(2026, 2, 1, 9, 30, 0, TimeSpan.Zero);
		using (var aborted = units.Begin(requiresNew: true))
		{
			await writer.RecordAsync(id, time.AddHours(1));
			await aborted.RollbackAsync();
		}
		(await ReadAsync()).ShouldBeNull();

		using (var grant = units.Begin(requiresNew: true))
		{
			await writer.RecordAsync(id, time);
			using (tenant.Change(Guid.NewGuid()))
				await grant.CompleteAsync();
		}
		(await ReadAsync()).ShouldBe(time);
		await writer.RecordAsync(id, time.AddMinutes(-1));
		using (tenant.Change(Guid.NewGuid()))
			await writer.RecordAsync(id, time.AddHours(1));
		(await ReadAsync()).ShouldBe(time);

		async Task<DateTimeOffset?> ReadAsync()
		{
			using var read = units.Begin(requiresNew: true, isTransactional: false);
			return (await users.GetByIdAsync(id)).LastSignInTime;
		}
	}
}
