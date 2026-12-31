using Volo.Abp.Uow;

namespace ShikshaMitra.HR.Payroll;

// Only the editor's read actions and metadata preparation opt in. Never infer
// the mapping from a request path, header or employee identifier.
public static class SalaryEditorRead
{
	private const string Key = "HR.SalaryEditorRead";
	private static readonly object Marker = new();

	public static IUnitOfWork Begin(IUnitOfWorkManager manager)
	{
		var unit = manager.Begin(requiresNew: true, isTransactional: false);
		unit.Items[Key] = Marker;
		return unit;
	}

	public static bool IsActive(IUnitOfWork? unit) =>
		unit is { Options.IsTransactional: false } && unit.Items.TryGetValue(Key, out var marker) &&
		ReferenceEquals(marker, Marker);
}
