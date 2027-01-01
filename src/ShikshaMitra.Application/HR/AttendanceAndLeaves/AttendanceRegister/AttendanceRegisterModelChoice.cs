using System.Threading;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.HR.AttendanceAndLeaves;

// Keep whichever mapping is useful first. A later request must not compile a second
// copy of the register queries when the background model finishes during a read.
public sealed class AttendanceRegisterModelChoice : ISingletonDependency
{
	private const int Unselected = 0;
	private const int Summary = 1;
	private const int Regular = 2;
	private int _choice;

	// Warmup may observe a decision, but only an actual read can select the summary.
	public bool MayUseSummary => Volatile.Read(ref _choice) != Regular;

	public bool SummarySelected => Volatile.Read(ref _choice) == Summary;

	public bool UseSummary() => Interlocked.CompareExchange(ref _choice, Summary, Unselected) != Regular;

	public void RegularModelReady() => Interlocked.CompareExchange(ref _choice, Regular, Unselected);
}
