using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Uow;

namespace ShikshaMitra.Students.Records;

internal sealed class StudentProfileReadContext : IDisposable
{
	private const string ContextKey = "ShikshaMitra.Students.ProfileRead";
	private readonly IUnitOfWork work;
	private readonly Guid? studentId;
	private readonly Guid tenantId;
	private readonly Guid actorId;
	private readonly object? previous;
	private readonly Dictionary<string, object?> reads = new(StringComparer.Ordinal);

	private StudentProfileReadContext(IUnitOfWork work, Guid? studentId, Guid tenantId, Guid actorId)
	{
		this.work = work;
		this.studentId = studentId;
		this.tenantId = tenantId;
		this.actorId = actorId;
		work.Items.TryGetValue(ContextKey, out previous);
		work.Items[ContextKey] = this;
	}

	internal static IDisposable? Begin(IUnitOfWork? work, Guid studentId, Guid? tenantId, Guid? actorId) =>
		work != null && tenantId.HasValue && actorId.HasValue
			? new StudentProfileReadContext(work, studentId, tenantId.Value, actorId.Value)
			: null;

	internal static IDisposable? BeginActorRead(IUnitOfWork? work, Guid? tenantId, Guid? actorId) =>
		work != null && tenantId.HasValue && actorId.HasValue && Get(work, tenantId, actorId) == null
			? new StudentProfileReadContext(work, null, tenantId.Value, actorId.Value)
			: null;

	internal static StudentProfileReadContext? Get(IUnitOfWork? work, Guid? tenantId, Guid? actorId, Guid? studentId = null) =>
		work?.Items.TryGetValue(ContextKey, out var item) == true && item is StudentProfileReadContext context &&
		ReferenceEquals(context.work, work) && context.tenantId == tenantId && context.actorId == actorId &&
		(!studentId.HasValue || context.studentId == studentId)
			? context
			: null;

	internal async Task<T> ReadAsync<T>(string key, Func<Task<T>> read)
	{
		if (reads.TryGetValue(key, out var existing)) return (T)existing!;
		var value = await read();
		reads.Add(key, value);
		return value;
	}

	internal Task<bool> HasPermissionAsync(IPermissionChecker checker, string name) =>
		ReadAsync("permission:" + name, () => checker.IsGrantedAsync(name));

	public void Dispose()
	{
		if (previous == null) work.Items.Remove(ContextKey);
		else work.Items[ContextKey] = previous;
	}
}
