using System.Threading.Tasks;
using Npgsql;
using ShikshaMitra.Migrations;
using Shouldly;

namespace ShikshaMitra.Students.Records;

public sealed partial class StudentRecordsApplicationPostgres_Tests
{
	[StudentRecordsApplicationPostgresFact]
	public async Task Retired_return_owner_journeys_release_only_unactivated_linked_work_and_keep_history()
	{
		// Initializing Client constructs the disposable migrated database.
		_ = Client;
		await using var connection = new NpgsqlConnection(factory.ConnectionString);
		await connection.OpenAsync();
		await using var transaction = await connection.BeginTransactionAsync();
		await using var command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = OwnerFixtureSql;
		await command.ExecuteNonQueryAsync();
		command.CommandText = CloseRetiredReturnOwnerJourneys.CloseOwnerJourneysSql;
		await command.ExecuteNonQueryAsync();
		await command.ExecuteNonQueryAsync();
		command.CommandText = AssertOwnerFixtureSql;
		((bool)(await command.ExecuteScalarAsync())!).ShouldBeTrue();
		await transaction.RollbackAsync();
	}

	internal const string OwnerFixtureSql = """
		DO $fixture$
		DECLARE name text;
		BEGIN
			FOREACH name IN ARRAY ARRAY['AppStudentRecordTransitions','AppStudentRecordReturnHandoffs','AppAdmissionApplicants',
				'AppAdmissionApplications','AppAdmissionApplicationWorkflowInstances','AppAdmissionApplicationStageInstances',
				'AppAdmissionAssessmentAttempts','AppAdmissionAssessmentSessions','AppAdmissionInquiries','AppAdmissionInquiryFollowUps',
				'AppAdmissionSeatReservations','AppAdmissionSeatPools','AppStudentOnboardingCases','AppStudentSeatReservations',
				'AppStudentIdentifierAllocations','AppStudentEnrollments','AppAdmissionApplicationDecisionHistories','AppStudentOnboardingEvents','AppAdmissionActivities']
			LOOP EXECUTE format('CREATE TEMP TABLE %I ON COMMIT DROP AS SELECT * FROM public.%I WITH NO DATA', name, name); END LOOP;
		END $fixture$;
		CREATE FUNCTION pg_temp.fixture_id(kind text, n integer) RETURNS uuid LANGUAGE sql IMMUTABLE AS $$ SELECT md5(kind || n::text)::uuid $$;

		-- 1: open Application; 2: finalized, unactivated Onboarding; 3: already activated;
		-- 4: unrelated admission; 5: inquiry-only Return; 6: cross-tenant mismatch.
		INSERT INTO "AppStudentRecordTransitions" ("Id","TenantId","Outcome","Status","StudentId","TargetAcademicYearId","ExtraProperties","IsDeleted")
		SELECT pg_temp.fixture_id('transition',n), pg_temp.fixture_id('tenant',1),'Return','Cancelled',pg_temp.fixture_id('student',n),pg_temp.fixture_id('year',1),
			jsonb_build_object('LegacyRetirement',jsonb_build_object('PreviousStatus','AwaitingAdmission'),'ReturnHandoffId',pg_temp.fixture_id('link',n)::text)::text,false
		FROM generate_series(1,6) n WHERE n <> 4;
		INSERT INTO "AppStudentRecordReturnHandoffs" ("Id","TenantId","TransitionId","StudentId","AcademicYearId","AdmissionApplicationId","AdmissionInquiryId","AdmissionOfferingId")
		SELECT pg_temp.fixture_id('link',n),pg_temp.fixture_id('tenant',1),pg_temp.fixture_id('transition',n),pg_temp.fixture_id('student',n),pg_temp.fixture_id('year',1),
			CASE WHEN n<>5 THEN pg_temp.fixture_id('app',n) END,pg_temp.fixture_id('inquiry',n),pg_temp.fixture_id('offering',1)
		FROM generate_series(1,6) n WHERE n<>4;
		INSERT INTO "AppAdmissionApplicants" ("Id","TenantId","ExistingStudentId","IsDeleted")
		SELECT pg_temp.fixture_id('applicant',n),pg_temp.fixture_id('tenant',CASE WHEN n=6 THEN 2 ELSE 1 END),pg_temp.fixture_id('student',n),false FROM generate_series(1,6) n;
		INSERT INTO "AppAdmissionInquiries" ("Id","TenantId","ApplicantId","AdmissionOfferingId","Status","IsDeleted")
		SELECT pg_temp.fixture_id('inquiry',n),pg_temp.fixture_id('tenant',CASE WHEN n=6 THEN 2 ELSE 1 END),pg_temp.fixture_id('applicant',n),pg_temp.fixture_id('offering',1),
			CASE WHEN n IN (2,3) THEN 5 ELSE 2 END,false FROM generate_series(1,6) n;
		INSERT INTO "AppAdmissionApplications" ("Id","TenantId","ApplicantId","InquiryId","AdmissionOfferingId","Status","CurrentStageInstanceId","StudentId","OnboardingCaseId","StudentEnrollmentId","EnrolledStudentId","IsDeleted")
		SELECT pg_temp.fixture_id('app',n),pg_temp.fixture_id('tenant',CASE WHEN n=6 THEN 2 ELSE 1 END),pg_temp.fixture_id('applicant',n),pg_temp.fixture_id('inquiry',n),
			pg_temp.fixture_id('offering',1),CASE WHEN n IN (2,3) THEN 11 ELSE 4 END,pg_temp.fixture_id('stage',n),
			CASE WHEN n IN (2,3) THEN pg_temp.fixture_id('student',n) END,CASE WHEN n IN (2,3) THEN pg_temp.fixture_id('onboard',n) END,
			CASE WHEN n=3 THEN pg_temp.fixture_id('enrollment',n) END,CASE WHEN n=3 THEN pg_temp.fixture_id('student',n) END,false
		FROM generate_series(1,6) n WHERE n<>5;
		-- A separate current application shares the first inquiry. Its follow-up must remain available.
		UPDATE "AppAdmissionApplications" SET "InquiryId"=pg_temp.fixture_id('inquiry',1) WHERE "Id"=pg_temp.fixture_id('app',4);
		INSERT INTO "AppAdmissionApplicationWorkflowInstances" ("Id","TenantId","ApplicationId","Status","IsDeleted")
		SELECT pg_temp.fixture_id('workflow',n),pg_temp.fixture_id('tenant',1),pg_temp.fixture_id('app',n),0,false FROM generate_series(1,4) n;
		INSERT INTO "AppAdmissionApplicationStageInstances" ("Id","TenantId","WorkflowInstanceId","Status")
		SELECT pg_temp.fixture_id('stage',n),pg_temp.fixture_id('tenant',1),pg_temp.fixture_id('workflow',n),1 FROM generate_series(1,4) n;
		INSERT INTO "AppAdmissionAssessmentSessions" ("Id","TenantId","BookedCount","IsDeleted")
		VALUES (pg_temp.fixture_id('session',1),pg_temp.fixture_id('tenant',1),2,false);
		INSERT INTO "AppAdmissionAssessmentAttempts" ("Id","TenantId","ApplicationId","SessionId","Status","Attendance","Marks","SubjectScoresJson","ExtraProperties","IsDeleted")
		SELECT pg_temp.fixture_id('attempt',n),pg_temp.fixture_id('tenant',1),pg_temp.fixture_id('app',1),pg_temp.fixture_id('session',1),
			'pending','pending',CASE WHEN n=2 THEN 90 END,'[]','{}',false FROM generate_series(1,2) n;
		INSERT INTO "AppAdmissionInquiryFollowUps" ("Id","TenantId","InquiryId","Status","IsDeleted")
		SELECT pg_temp.fixture_id('followup',n),pg_temp.fixture_id('tenant',1),pg_temp.fixture_id('inquiry',n),0,false FROM generate_series(1,5) n;
		INSERT INTO "AppAdmissionSeatPools" ("Id","TenantId","ReservedCount","ConfirmedCount","IsDeleted")
		VALUES (pg_temp.fixture_id('pool',1),pg_temp.fixture_id('tenant',1),2,2,false);
		INSERT INTO "AppAdmissionSeatReservations" ("Id","TenantId","PoolId","ApplicationId","Status","IsDeleted")
		SELECT pg_temp.fixture_id('seat',n),pg_temp.fixture_id('tenant',1),pg_temp.fixture_id('pool',1),pg_temp.fixture_id('app',n),
			CASE WHEN n IN (1,4) THEN 0 ELSE 1 END,false FROM generate_series(1,4) n;
		INSERT INTO "AppStudentEnrollments" ("Id","TenantId","StudentId","AcademicYearId","IsActive","IsDeleted")
		VALUES (pg_temp.fixture_id('enrollment',3),pg_temp.fixture_id('tenant',1),pg_temp.fixture_id('student',3),pg_temp.fixture_id('year',1),true,false);
		INSERT INTO "AppStudentOnboardingCases" ("Id","TenantId","ApplicationId","StudentId","AcademicYearId","OfferingId","Status","StudentEnrollmentId","SeatReservationId","IdentifierAllocationId","ExtraProperties","IsDeleted")
		SELECT pg_temp.fixture_id('onboard',n),pg_temp.fixture_id('tenant',1),pg_temp.fixture_id('app',n),pg_temp.fixture_id('student',n),
			pg_temp.fixture_id('year',1),pg_temp.fixture_id('offering',1),CASE WHEN n=2 THEN 1 ELSE 6 END,CASE WHEN n=3 THEN pg_temp.fixture_id('enrollment',n) END,
			pg_temp.fixture_id('legacy-seat',n),pg_temp.fixture_id('identifier',n),
			jsonb_build_object('RecordReturnTransitionId',pg_temp.fixture_id('transition',n)::text)::text,false FROM generate_series(2,3) n;
		INSERT INTO "AppStudentSeatReservations" ("Id","TenantId","OnboardingCaseId","Status","IsDeleted")
		SELECT pg_temp.fixture_id('legacy-seat',n),pg_temp.fixture_id('tenant',1),pg_temp.fixture_id('onboard',n),CASE WHEN n=2 THEN 0 ELSE 1 END,false FROM generate_series(2,3) n;
		INSERT INTO "AppStudentIdentifierAllocations" ("Id","TenantId","OnboardingCaseId","Status","IsDeleted")
		SELECT pg_temp.fixture_id('identifier',n),pg_temp.fixture_id('tenant',1),pg_temp.fixture_id('onboard',n),CASE WHEN n=2 THEN 0 ELSE 1 END,false FROM generate_series(2,3) n;
		""";
	internal const string AssertOwnerFixtureSql = """
		SELECT (SELECT "Status" FROM "AppAdmissionApplications" WHERE "Id"=pg_temp.fixture_id('app',1))=2
		AND (SELECT "Status" FROM "AppAdmissionApplications" WHERE "Id"=pg_temp.fixture_id('app',2))=11
		AND (SELECT "Status" FROM "AppAdmissionApplications" WHERE "Id"=pg_temp.fixture_id('app',4))=4
		AND (SELECT "Status" FROM "AppAdmissionApplications" WHERE "Id"=pg_temp.fixture_id('app',6))=4
		AND (SELECT "Status" FROM "AppAdmissionApplicationStageInstances" WHERE "Id"=pg_temp.fixture_id('stage',1))=5
		AND (SELECT "Status" FROM "AppAdmissionApplicationWorkflowInstances" WHERE "Id"=pg_temp.fixture_id('workflow',1))=2
		AND (SELECT "BookedCount" FROM "AppAdmissionAssessmentSessions")=1
		AND (SELECT "Status" FROM "AppAdmissionAssessmentAttempts" WHERE "Id"=pg_temp.fixture_id('attempt',2))='pending'
		AND (SELECT count(*) FROM "AppAdmissionSeatReservations" WHERE "Status"=3)=2
		AND (SELECT "ReservedCount"=1 AND "ConfirmedCount"=1 FROM "AppAdmissionSeatPools")
		AND (SELECT "Status" FROM "AppStudentOnboardingCases" WHERE "Id"=pg_temp.fixture_id('onboard',2))=5
		AND (SELECT "Status"=6 AND "StudentEnrollmentId"=pg_temp.fixture_id('enrollment',3) FROM "AppStudentOnboardingCases" WHERE "Id"=pg_temp.fixture_id('onboard',3))
		AND (SELECT "Status" FROM "AppStudentSeatReservations" WHERE "Id"=pg_temp.fixture_id('legacy-seat',2))=2
		AND (SELECT "Status" FROM "AppStudentIdentifierAllocations" WHERE "Id"=pg_temp.fixture_id('identifier',2))=2
		AND (SELECT "Status" FROM "AppStudentIdentifierAllocations" WHERE "Id"=pg_temp.fixture_id('identifier',3))=1
		AND (SELECT "Status" FROM "AppAdmissionInquiries" WHERE "Id"=pg_temp.fixture_id('inquiry',5))=7
		AND (SELECT count(*) FROM "AppAdmissionApplicationDecisionHistories")=1
		AND (SELECT count(*) FROM "AppStudentOnboardingEvents")=1
		AND (SELECT count(*) FROM "AppAdmissionActivities")=2
		AND (SELECT "Status" FROM "AppAdmissionInquiryFollowUps" WHERE "Id"=pg_temp.fixture_id('followup',1))=0
		AND (SELECT "Status" FROM "AppAdmissionInquiryFollowUps" WHERE "Id"=pg_temp.fixture_id('followup',5))=2
		AND (SELECT count(*) FROM "AppStudentRecordReturnHandoffs")=5
		AND (SELECT "IsActive" FROM "AppStudentEnrollments" WHERE "Id"=pg_temp.fixture_id('enrollment',3));
		""";
}
