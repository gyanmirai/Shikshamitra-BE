using System;
using Volo.Abp.Identity;

namespace ShikshaMitra.Security.Users;

public sealed class GetUserDirectoryInput : GetIdentityUsersInput
{
	public Guid? RoleId { get; set; }
}
