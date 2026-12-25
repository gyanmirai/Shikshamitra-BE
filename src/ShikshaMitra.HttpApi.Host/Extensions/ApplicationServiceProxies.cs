using System;
using System.Linq;
using System.Reflection;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Application.Communication;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.Extensions;

internal static class ApplicationServiceProxies
{
	public static bool CanSkipClassProxy(Type type)
	{
		// Interface interception is independent. Limit this to our direct subclasses
		// so inherited CRUD methods and custom base classes keep their proxies.
		if (type.Assembly != typeof(ShikshaMitraApplicationModule).Assembly ||
			type.BaseType != typeof(ApplicationService))
			return false;

		// These services call the inherited policy or localization hooks.
		if (type == typeof(CommunicationAppService) || type == typeof(CalendarCommunicationAppService) ||
			type == typeof(AssignmentAppService) || type == typeof(AssignmentV2AppService))
			return false;

		const BindingFlags declared = BindingFlags.Instance | BindingFlags.DeclaredOnly |
			BindingFlags.Public | BindingFlags.NonPublic;
		return !type.GetMethods(declared).Any(method => method.IsVirtual && !method.IsFinal);
	}
}
