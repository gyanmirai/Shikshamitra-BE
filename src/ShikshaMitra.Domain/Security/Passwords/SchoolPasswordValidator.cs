using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Volo.Abp;
using Volo.Abp.MultiTenancy;
using IdentityUser = Volo.Abp.Identity.IdentityUser;

namespace ShikshaMitra.Security.Passwords;

public sealed class SchoolPasswordValidator(ICurrentTenant currentTenant) : IPasswordValidator<IdentityUser>
{
	private const string CommonCode = "PasswordCommonOrCompromised";
	private const string ContextCode = "PasswordContextual";
	private const string CommonMessage = "This password is commonly used. Choose a different, longer password.";
	private const string ContextMessage = "Avoid predictable words, account details, school names and roles in your password.";
	private static readonly string[] ContextWords = [
		"shikshamitra", "shikskamitra", "gyanmirai", "school", "admin", "administrator", "principal", "teacher",
		"student", "parent", "finance", "payroll", "hr", "password", "qwerty", "welcome", "letmein"
	];

	public Task<IdentityResult> ValidateAsync(UserManager<IdentityUser> manager, IdentityUser user, string? password)
	{
		if (string.IsNullOrEmpty(password))
			return Task.FromResult(IdentityResult.Success);

		if (CommonPasswordBlocklist.Contains(password))
			return Fail(CommonCode, CommonMessage);

		var contextual = LettersOnly(password);
		if (contextual.Length > 0 && ContextWords.Concat([
			user.UserName, user.Email?.Split('@')[0],
			user.TenantId == currentTenant.Id ? currentTenant.Name : null
		]).Any(word => MatchesContext(contextual, word)))
			return Fail(ContextCode, ContextMessage);

		return Task.FromResult(IdentityResult.Success);
	}

	private static string LettersOnly(string value) => new(value.Where(char.IsLetter).ToArray());

	private static bool MatchesContext(string password, string? word)
	{
		if (string.IsNullOrWhiteSpace(word)) return false;
		var root = LettersOnly(word);
		return root.Length >= 2 && string.Equals(password, root, StringComparison.OrdinalIgnoreCase);
	}

	private static Task<IdentityResult> Fail(string code, string description) =>
		Task.FromResult(IdentityResult.Failed(new IdentityError { Code = code, Description = description }));

	public static BusinessException? PolicyRejection(IdentityResult result)
	{
		if (result.Errors.Any(error => error.Code == CommonCode))
			return new BusinessException("Volo.Abp.Identity:" + CommonCode, CommonMessage);
		if (result.Errors.Any(error => error.Code == ContextCode))
			return new BusinessException("Volo.Abp.Identity:" + ContextCode, ContextMessage);
		return null;
	}
}
