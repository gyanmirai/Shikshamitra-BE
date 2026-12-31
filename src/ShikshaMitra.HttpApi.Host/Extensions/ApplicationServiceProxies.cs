using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Autofac.Builder;
using Autofac.Extras.DynamicProxy;
using Serilog;
using ShikshaMitra.Academic.HomeworkAssignment;
using ShikshaMitra.Application.Communication;
using Volo.Abp.Application.Services;
using Volo.Abp.Identity;

namespace ShikshaMitra.Extensions;

internal static class ApplicationServiceProxies
{
	public static Task PrepareAsync() => StartupPreparation.Run(() =>
	{
		try
		{
			// Autofac caches class proxy types. These standalone descriptors are never
			// registered or resolved. ABP still selects the interceptors for every service.
			// These managers have large virtual APIs outside the application assembly.
			RegistrationBuilder.ForType(typeof(IdentityUserManager)).EnableClassInterceptors();
			RegistrationBuilder.ForType(typeof(OrganizationUnitManager)).EnableClassInterceptors();

			foreach (var type in typeof(ShikshaMitraApplicationModule).Assembly.GetExportedTypes())
			{
				if (!type.IsClass || type.IsAbstract || type.IsSealed || type.ContainsGenericParameters ||
					!typeof(ApplicationService).IsAssignableFrom(type) || CanSkipClassProxy(type))
					continue;

				RegistrationBuilder.ForType(type).EnableClassInterceptors();
			}
		}
		catch (Exception exception)
		{
			Log.Warning("Class proxy warmup stopped ({ExceptionType}).", exception.GetType().Name);
		}
	});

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
