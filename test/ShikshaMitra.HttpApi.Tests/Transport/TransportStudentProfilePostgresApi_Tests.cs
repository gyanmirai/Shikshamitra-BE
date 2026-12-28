using System.Threading.Tasks;
using ShikshaMitra.Students.Records;
using Xunit;

namespace ShikshaMitra.Transport;

[Collection(ApiTestCollection.Name)]
[Trait("Database", "PostgreSQL")]
public sealed class TransportStudentProfilePostgresApi_Tests
{
	[StudentRecordsApplicationPostgresFact]
	public async Task Student_profile_assignment_and_discontinuation_use_persisted_postgres_records()
	{
		await using var factory = new StudentRecordsApplicationPostgresTestFactory();
		var transport = new TransportCoreApi_Tests(factory);
		await transport.Student_transport_profile_requires_both_read_permissions_and_preserves_exact_student_states();
		await transport.Transport_Applications_Should_Approve_Student_And_Create_Member_Assignment();
		await transport.Student_discontinuation_requires_permissions_preview_and_preserves_scheduled_service();
	}
}
