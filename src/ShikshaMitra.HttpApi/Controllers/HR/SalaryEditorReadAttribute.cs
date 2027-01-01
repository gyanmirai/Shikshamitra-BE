using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.Payroll;
using Volo.Abp.Uow;

namespace ShikshaMitra.Controllers.HR;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class SalaryEditorReadAttribute : Attribute, IAsyncActionFilter
{
	public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
	{
		var http = context.HttpContext;
		using var unit = SalaryEditorRead.Begin(http.RequestServices.GetRequiredService<IUnitOfWorkManager>());
		var result = await next();
		if (result.Exception == null) await unit.CompleteAsync(http.RequestAborted);
	}
}
