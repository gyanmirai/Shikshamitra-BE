using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using ShikshaMitra.Security.Passwords;
using Shouldly;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Xunit;
using IdentityUser = Volo.Abp.Identity.IdentityUser;
using IdentityUserManager = Volo.Abp.Identity.IdentityUserManager;

namespace ShikshaMitra.Security;

public class SchoolPasswordValidator_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	private const string Strong = "Synthetic-River-Lantern-29!";
	private const string Changed = "Synthetic-Maple-Harbor-39!";
	private const string Common = "Password1!";

	[Fact]
	public void Pinned_blocklist_is_loaded_and_has_expected_entries()
	{
		CommonPasswordBlocklist.Count.ShouldBe(97746);
		CommonPasswordBlocklist.Contains(Common).ShouldBeTrue();
		CommonPasswordBlocklist.Contains(Common.ToUpperInvariant()).ShouldBeTrue();
		CommonPasswordBlocklist.Contains(Strong).ShouldBeFalse();
	}

	[Fact]
	public void Policy_translation_uses_only_recognized_codes_and_fixed_messages()
	{
		var rejected = IdentityResult.Failed(new IdentityError {
			Code = "PasswordCommonOrCompromised", Description = "Untrusted description"
		});
		var problem = SchoolPasswordValidator.PolicyRejection(rejected);
		problem.ShouldNotBeNull();
		problem.Code.ShouldBe("Volo.Abp.Identity:PasswordCommonOrCompromised");
		problem.Message.ShouldContain("commonly used");
		problem.Message.ShouldNotContain("Untrusted description");
		SchoolPasswordValidator.PolicyRejection(IdentityResult.Failed(new IdentityError { Code = "InvalidToken" })).ShouldBeNull();
	}

	[Fact]
	public async Task Identity_user_manager_rejects_common_passwords_for_create_change_and_reset()
	{
		using var tenant = GetRequiredService<ICurrentTenant>().Change(Guid.NewGuid(), "Synthetic School");
		var users = GetRequiredService<IdentityUserManager>();
		users.PasswordValidators.OfType<SchoolPasswordValidator>().Count().ShouldBe(1);
		var user = NewUser();
		await WithUnitOfWorkAsync(async () =>
		{
			var denied = await users.CreateAsync(user, Common);
			denied.Succeeded.ShouldBeFalse();
			denied.Errors.ShouldContain(error => error.Code == "PasswordCommonOrCompromised");
			(await users.CreateAsync(user, Strong)).Succeeded.ShouldBeTrue();
			(await users.CheckPasswordAsync(user, Strong)).ShouldBeTrue();

			var change = await Should.ThrowAsync<AbpIdentityResultException>(() => users.ChangePasswordAsync(user, Strong, Common));
			change.IdentityResult.Errors.ShouldContain(error => error.Code == "PasswordCommonOrCompromised");
			(await users.CheckPasswordAsync(user, Strong)).ShouldBeTrue();
			await Should.ThrowAsync<AbpIdentityResultException>(() => users.ChangePasswordAsync(user, "Wrong-current-29!", Changed));
			const string intermediate = "Synthetic-Spruce-Orbit-82!";
			(await users.ChangePasswordAsync(user, Strong, intermediate)).Succeeded.ShouldBeTrue();

			var token = await users.GeneratePasswordResetTokenAsync(user);
			var reset = await users.ResetPasswordAsync(user, token, Common);
			reset.Succeeded.ShouldBeFalse();
			reset.Errors.ShouldContain(error => error.Code == "PasswordCommonOrCompromised");
			(await users.CheckPasswordAsync(user, intermediate)).ShouldBeTrue();
			(await users.ResetPasswordAsync(user, token, Changed)).Succeeded.ShouldBeTrue();
			(await users.CheckPasswordAsync(user, Changed)).ShouldBeTrue();
			(await users.CheckPasswordAsync(user, Changed.ToUpperInvariant())).ShouldBeFalse();
		});
	}

	[Theory]
	[InlineData("SyntheticSchool123!")]
	[InlineData("ShikshaMitra123!")]
	[InlineData("Gyanmirai123!")]
	[InlineData("Password123!")]
	[InlineData("Teacher123!")]
	[InlineData("FixtureStaff123!")]
	[InlineData("Mailbox123!")]
	public async Task Predictable_context_words_with_simple_variations_are_rejected(string password)
	{
		using var tenant = GetRequiredService<ICurrentTenant>().Change(Guid.NewGuid(), "Synthetic School");
		var users = GetRequiredService<IdentityUserManager>();
		var user = new IdentityUser(Guid.NewGuid(), "FixtureStaff", "Mailbox@example.test", GetRequiredService<ICurrentTenant>().Id);
		var validator = GetRequiredService<IPasswordValidator<IdentityUser>>() as SchoolPasswordValidator
			?? users.PasswordValidators.OfType<SchoolPasswordValidator>().Single();
		var result = await validator.ValidateAsync(users, user, password);
		result.Succeeded.ShouldBeFalse();
		result.Errors.ShouldContain(error => error.Code == "PasswordContextual" || error.Code == "PasswordCommonOrCompromised");
	}

	[Fact]
	public async Task Strong_passphrases_with_context_as_one_component_are_allowed()
	{
		using var tenant = GetRequiredService<ICurrentTenant>().Change(Guid.NewGuid(), "Synthetic School");
		var users = GetRequiredService<IdentityUserManager>();
		var validator = users.PasswordValidators.OfType<SchoolPasswordValidator>().Single();
		(await validator.ValidateAsync(users, NewUser(), "Synthetic School-Maple Lantern 29!")).Succeeded.ShouldBeTrue();
	}

	private IdentityUser NewUser() => new(Guid.NewGuid(), $"fixture-{Guid.NewGuid():N}", $"{Guid.NewGuid():N}@example.test",
		GetRequiredService<ICurrentTenant>().Id);
}
