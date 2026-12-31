using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Infrastructure.Safety;

public sealed class StartupModelSource_Tests(ShikshaMitraApiTestFactory factory)
	: IClassFixture<ShikshaMitraApiTestFactory>
{
	[Fact]
	public async Task Parallel_model_builds_have_distinct_sources_and_requests_reuse_the_regular_model()
	{
		await using var first = factory.Services.CreateAsyncScope();
		await using var second = factory.Services.CreateAsyncScope();
		var regular = first.ServiceProvider.GetRequiredService<ShikshaMitraDbContext>();
		var directory = first.ServiceProvider.GetRequiredService<EmployeeDirectoryDbContext>();
		var next = second.ServiceProvider.GetRequiredService<ShikshaMitraDbContext>();

		var source = regular.GetService<IModelSource>();
		source.ShouldBeSameAs(next.GetService<IModelSource>());
		regular.Model.ShouldBeSameAs(next.Model);
		if (Environment.ProcessorCount > 1)
			source.ShouldNotBeSameAs(directory.GetService<IModelSource>());
		else
			source.ShouldBeSameAs(directory.GetService<IModelSource>());
	}
}
