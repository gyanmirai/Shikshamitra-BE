using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShikshaMitra.EntityFrameworkCore;

namespace ShikshaMitra.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261226140000_CloseRetiredReturnOwnerJourneys")]
public class CloseRetiredReturnOwnerJourneys : Migration
{
	// Follow the Admissions End Journey and preactivation Onboarding cancellation
	// ownership rules. Only provenance-matched retired returns are eligible.
	public const string CloseOwnerJourneysSql = """
		LOCK TABLE "AppStudentRecordTransitions", "AppStudentRecordReturnHandoffs",
			"AppAdmissionApplicants", "AppAdmissionApplications", "AppAdmissionApplicationWorkflowInstances",
			"AppAdmissionApplicationStageInstances", "AppAdmissionAssessmentAttempts", "AppAdmissionAssessmentSessions",
			"AppAdmissionInquiries", "AppAdmissionInquiryFollowUps", "AppAdmissionSeatReservations", "AppAdmissionSeatPools",
			"AppStudentOnboardingCases", "AppStudentSeatReservations", "AppStudentIdentifierAllocations", "AppStudentEnrollments" IN SHARE ROW EXCLUSIVE MODE;

		CREATE TEMP TABLE retired_return_links ON COMMIT DROP AS
		SELECT h."Id", h."TenantId", h."TransitionId", h."StudentId", h."AcademicYearId",
			h."AdmissionApplicationId", h."AdmissionInquiryId", h."AdmissionOfferingId"
		FROM "AppStudentRecordReturnHandoffs" h
		JOIN "AppStudentRecordTransitions" t ON t."Id" = h."TransitionId" AND t."TenantId" = h."TenantId"
			AND t."StudentId" = h."StudentId" AND t."TargetAcademicYearId" = h."AcademicYearId"
			AND t."ExtraProperties"::jsonb->>'ReturnHandoffId' = h."Id"::text
		WHERE NOT t."IsDeleted" AND t."Outcome" = 'Return' AND t."Status" = 'Cancelled'
			AND t."ExtraProperties"::jsonb ? 'LegacyRetirement';

		CREATE TEMP TABLE retired_return_apps ON COMMIT DROP AS
		SELECT DISTINCT a."Id", a."TenantId", a."InquiryId", a."ApplicantId", a."Status",
			a."CurrentStageInstanceId", h."TransitionId", h."StudentId", h."AcademicYearId", h."AdmissionOfferingId",
			a."StudentId" AS "FinalizedStudentId", a."OnboardingCaseId", a."StudentEnrollmentId", a."EnrolledStudentId"
		FROM retired_return_links h
		JOIN "AppAdmissionApplications" a ON a."TenantId" = h."TenantId" AND a."AdmissionOfferingId" = h."AdmissionOfferingId"
			AND (a."Id" = h."AdmissionApplicationId" OR
				(h."AdmissionApplicationId" IS NULL AND a."InquiryId" = h."AdmissionInquiryId"))
		JOIN "AppAdmissionApplicants" applicant ON applicant."Id" = a."ApplicantId" AND applicant."TenantId" = a."TenantId"
			AND applicant."ExistingStudentId" = h."StudentId" AND NOT applicant."IsDeleted"
		WHERE NOT a."IsDeleted";

		CREATE TEMP TABLE retired_open_apps ON COMMIT DROP AS
		SELECT DISTINCT "Id", "TenantId", "InquiryId", "ApplicantId", "Status", "CurrentStageInstanceId"
		FROM retired_return_apps a
		WHERE "FinalizedStudentId" IS NULL AND "OnboardingCaseId" IS NULL AND "StudentEnrollmentId" IS NULL
			AND "EnrolledStudentId" IS NULL AND "Status" IN (0, 1, 4, 5, 6, 7, 8)
			AND NOT EXISTS (SELECT 1 FROM "AppStudentEnrollments" e WHERE e."TenantId" = a."TenantId" AND e."StudentId" = a."StudentId"
				AND e."AcademicYearId" = a."AcademicYearId" AND e."IsActive" AND NOT e."IsDeleted");

		CREATE TEMP TABLE retired_onboarding ON COMMIT DROP AS
		SELECT DISTINCT c."Id", c."TenantId", c."ApplicationId", c."SeatReservationId", c."IdentifierAllocationId", c."Status"
		FROM retired_return_apps a
		JOIN "AppStudentOnboardingCases" c ON c."Id" = a."OnboardingCaseId" AND c."ApplicationId" = a."Id"
			AND c."TenantId" = a."TenantId" AND c."StudentId" = a."StudentId" AND c."AcademicYearId" = a."AcademicYearId"
			AND c."OfferingId" = a."AdmissionOfferingId" AND c."ExtraProperties"::jsonb->>'RecordReturnTransitionId' = a."TransitionId"::text
		WHERE NOT c."IsDeleted" AND c."StudentEnrollmentId" IS NULL AND a."StudentEnrollmentId" IS NULL
			AND a."EnrolledStudentId" IS NULL AND c."Status" IN (0, 1, 2, 3, 6)
			AND NOT EXISTS (SELECT 1 FROM "AppStudentEnrollments" e WHERE e."TenantId" = c."TenantId" AND e."StudentId" = c."StudentId"
				AND e."AcademicYearId" = c."AcademicYearId" AND e."IsActive" AND NOT e."IsDeleted");

		-- Inquiry-only returns are ended only when no other open or finalized admission uses that inquiry.
		CREATE TEMP TABLE retired_inquiries ON COMMIT DROP AS
		SELECT DISTINCT i."Id", i."TenantId", i."ApplicantId", i."Status"
		FROM retired_return_links h
		JOIN "AppAdmissionInquiries" i ON i."Id" = h."AdmissionInquiryId" AND i."TenantId" = h."TenantId"
			AND i."AdmissionOfferingId" = h."AdmissionOfferingId"
		JOIN "AppAdmissionApplicants" p ON p."Id" = i."ApplicantId" AND p."TenantId" = i."TenantId"
			AND p."ExistingStudentId" = h."StudentId" AND NOT p."IsDeleted"
		WHERE NOT i."IsDeleted" AND i."Status" IN (0, 1, 2, 3, 4)
			AND NOT EXISTS (SELECT 1 FROM "AppAdmissionApplications" a WHERE a."TenantId" = i."TenantId"
				AND a."InquiryId" = i."Id" AND NOT a."IsDeleted" AND a."Status" NOT IN (2, 3, 9)
				AND NOT EXISTS (SELECT 1 FROM retired_open_apps x WHERE x."Id" = a."Id" AND x."TenantId" = a."TenantId"));

		UPDATE "AppAdmissionApplications" a SET "Status" = 2, "CurrentStageInstanceId" = NULL,
			"DecisionAt" = CURRENT_TIMESTAMP, "DecisionBy" = NULL, "DecisionReason" = 'Student Return feature retired',
			"LastModificationTime" = CURRENT_TIMESTAMP, "LastModifierId" = NULL, "ConcurrencyStamp" = gen_random_uuid()::text
		FROM retired_open_apps x WHERE a."Id" = x."Id" AND a."TenantId" = x."TenantId";
		INSERT INTO "AppAdmissionApplicationDecisionHistories" ("Id", "TenantId", "ApplicationId", "Status", "Reason", "OccurredAt", "Action", "StageInstanceId", "MetadataJson", "ExtraProperties", "ConcurrencyStamp", "CreationTime", "IsDeleted")
		SELECT gen_random_uuid(), "TenantId", "Id", 2, 'Student Return feature retired', CURRENT_TIMESTAMP, 'feature-retired', "CurrentStageInstanceId",
			jsonb_build_object('PreviousStatus', "Status", 'ActorName', 'System')::text, '{}', gen_random_uuid()::text, CURRENT_TIMESTAMP, false
		FROM retired_open_apps;

		UPDATE "AppAdmissionApplicationStageInstances" s SET "Status" = 5, "CompletedAt" = CURRENT_TIMESTAMP,
			"CompletedBy" = NULL, "CompletionReason" = 'Student Return feature retired'
		FROM "AppAdmissionApplicationWorkflowInstances" w JOIN retired_open_apps x ON x."Id" = w."ApplicationId" AND x."TenantId" = w."TenantId"
		WHERE s."WorkflowInstanceId" = w."Id" AND s."TenantId" = w."TenantId" AND NOT w."IsDeleted" AND s."Status" IN (0, 1);
		UPDATE "AppAdmissionApplicationWorkflowInstances" w SET "Status" = 2,
			"CompletedAt" = COALESCE(w."CompletedAt", CURRENT_TIMESTAMP), "LastModificationTime" = CURRENT_TIMESTAMP,
			"LastModifierId" = NULL, "ConcurrencyStamp" = gen_random_uuid()::text
		FROM retired_open_apps x WHERE w."ApplicationId" = x."Id" AND w."TenantId" = x."TenantId" AND NOT w."IsDeleted" AND w."Status" IN (0, 1, 4);

		WITH released AS (
			UPDATE "AppAdmissionAssessmentAttempts" a SET "Status" = 'cancelled', "Notes" = 'Student Return feature retired',
				"LastModificationTime" = CURRENT_TIMESTAMP, "LastModifierId" = NULL, "ConcurrencyStamp" = gen_random_uuid()::text
			FROM retired_open_apps x WHERE a."ApplicationId" = x."Id" AND a."TenantId" = x."TenantId" AND NOT a."IsDeleted"
				AND a."Status" = 'pending' AND a."Attendance" = 'pending' AND a."Marks" IS NULL
				AND COALESCE(a."ExtraProperties"::jsonb->>'AdmissionAssessmentSubjectMarksEntered', 'false') <> 'true'
				AND COALESCE(jsonb_typeof(NULLIF(a."SubjectScoresJson", '')::jsonb), 'null') IN ('array', 'null')
				AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(CASE WHEN jsonb_typeof(NULLIF(a."SubjectScoresJson", '')::jsonb) = 'array' THEN a."SubjectScoresJson"::jsonb ELSE '[]'::jsonb END) s
					WHERE COALESCE(s->'Marks', s->'marks', 'null'::jsonb) <> 'null'::jsonb)
			RETURNING a."SessionId", a."TenantId"
		), counts AS (SELECT "SessionId", "TenantId", count(*) AS total FROM released GROUP BY "SessionId", "TenantId")
		UPDATE "AppAdmissionAssessmentSessions" s SET "BookedCount" = GREATEST(0, s."BookedCount" - counts.total),
			"LastModificationTime" = CURRENT_TIMESTAMP, "LastModifierId" = NULL, "ConcurrencyStamp" = gen_random_uuid()::text
		FROM counts WHERE s."Id" = counts."SessionId" AND s."TenantId" = counts."TenantId" AND NOT s."IsDeleted";

		UPDATE "AppAdmissionInquiryFollowUps" f SET "Status" = 2, "CompletedAt" = CURRENT_TIMESTAMP, "CompletedBy" = NULL,
			"CompletionNote" = 'Student Return feature retired', "LastModificationTime" = CURRENT_TIMESTAMP, "LastModifierId" = NULL, "ConcurrencyStamp" = gen_random_uuid()::text
		WHERE NOT f."IsDeleted" AND f."Status" = 0 AND EXISTS (SELECT 1 FROM retired_inquiries i WHERE i."Id" = f."InquiryId" AND i."TenantId" = f."TenantId");
		UPDATE "AppAdmissionInquiries" i SET "Status" = 7, "LastActivityAt" = CURRENT_TIMESTAMP,
			"LastModificationTime" = CURRENT_TIMESTAMP, "LastModifierId" = NULL, "ConcurrencyStamp" = gen_random_uuid()::text
		FROM retired_inquiries x WHERE i."Id" = x."Id" AND i."TenantId" = x."TenantId";

		UPDATE "AppStudentOnboardingCases" c SET "Status" = 5, "CancelledAt" = CURRENT_TIMESTAMP,
			"CancellationReason" = 'Student Return feature retired', "LastModificationTime" = CURRENT_TIMESTAMP,
			"LastModifierId" = NULL, "ConcurrencyStamp" = gen_random_uuid()::text
		FROM retired_onboarding x WHERE c."Id" = x."Id" AND c."TenantId" = x."TenantId";
		INSERT INTO "AppStudentOnboardingEvents" ("Id", "TenantId", "OnboardingCaseId", "EventType", "Description", "MetadataJson", "CreationTime")
		SELECT gen_random_uuid(), "TenantId", "Id", 'FeatureRetired', 'Student Return onboarding cancelled before activation',
			jsonb_build_object('PreviousStatus', "Status", 'ActorName', 'System')::text, CURRENT_TIMESTAMP
		FROM retired_onboarding;
		UPDATE "AppStudentSeatReservations" s SET "Status" = 2, "ReleasedAt" = CURRENT_TIMESTAMP, "ReleaseReason" = 'Student Return feature retired',
			"LastModificationTime" = CURRENT_TIMESTAMP, "LastModifierId" = NULL, "ConcurrencyStamp" = gen_random_uuid()::text
		FROM retired_onboarding x WHERE s."Id" = x."SeatReservationId" AND s."OnboardingCaseId" = x."Id"
			AND s."TenantId" = x."TenantId" AND NOT s."IsDeleted" AND s."Status" = 0;
		UPDATE "AppStudentIdentifierAllocations" i SET "Status" = 2, "LastModificationTime" = CURRENT_TIMESTAMP,
			"LastModifierId" = NULL, "ConcurrencyStamp" = gen_random_uuid()::text
		FROM retired_onboarding x WHERE i."Id" = x."IdentifierAllocationId" AND i."OnboardingCaseId" = x."Id"
			AND i."TenantId" = x."TenantId" AND NOT i."IsDeleted" AND i."Status" = 0;

		WITH close_apps AS (
			SELECT "Id" AS "ApplicationId", "TenantId" FROM retired_open_apps
			UNION SELECT "ApplicationId", "TenantId" FROM retired_onboarding
		), held AS (
			SELECT r."Id", r."TenantId", r."PoolId", r."Status"
			FROM "AppAdmissionSeatReservations" r JOIN close_apps a ON a."ApplicationId" = r."ApplicationId" AND a."TenantId" = r."TenantId"
			WHERE NOT r."IsDeleted" AND r."Status" IN (0, 1, 2)
		), released AS (
			UPDATE "AppAdmissionSeatReservations" r SET "Status" = 3, "ExpiresAt" = NULL, "ReleasedAt" = CURRENT_TIMESTAMP,
				"LastActorId" = NULL, "LastReason" = 'Student Return feature retired', "LastModificationTime" = CURRENT_TIMESTAMP,
				"LastModifierId" = NULL, "ConcurrencyStamp" = gen_random_uuid()::text
			FROM held h WHERE r."Id" = h."Id" AND r."TenantId" = h."TenantId"
			RETURNING h."TenantId", h."PoolId", h."Status"
		), counts AS (
			SELECT "TenantId", "PoolId", count(*) FILTER (WHERE "Status" = 0) reserved, count(*) FILTER (WHERE "Status" = 1) confirmed
			FROM released GROUP BY "TenantId", "PoolId"
		)
		UPDATE "AppAdmissionSeatPools" p SET "ReservedCount" = GREATEST(0, p."ReservedCount" - counts.reserved),
			"ConfirmedCount" = GREATEST(0, p."ConfirmedCount" - counts.confirmed), "LastModificationTime" = CURRENT_TIMESTAMP,
			"LastModifierId" = NULL, "ConcurrencyStamp" = gen_random_uuid()::text
		FROM counts WHERE p."Id" = counts."PoolId" AND p."TenantId" = counts."TenantId" AND NOT p."IsDeleted";

		INSERT INTO "AppAdmissionActivities" ("Id", "TenantId", "ApplicantId", "ApplicationId", "InquiryId", "ActivityType", "Description", "OccurredAt", "MetadataJson", "ExtraProperties", "ConcurrencyStamp", "CreationTime", "IsDeleted")
		SELECT gen_random_uuid(), "TenantId", "ApplicantId", "Id", "InquiryId", 'StudentReturnRetired', 'Admission journey closed by Student Return retirement',
			CURRENT_TIMESTAMP, jsonb_build_object('PreviousStatus', "Status", 'ActorName', 'System')::text, '{}', gen_random_uuid()::text, CURRENT_TIMESTAMP, false
		FROM retired_open_apps
		UNION ALL
		SELECT gen_random_uuid(), "TenantId", "ApplicantId", NULL, "Id", 'StudentReturnRetired', 'Inquiry closed by Student Return retirement',
			CURRENT_TIMESTAMP, jsonb_build_object('PreviousStatus', "Status", 'ActorName', 'System')::text, '{}', gen_random_uuid()::text, CURRENT_TIMESTAMP, false
		FROM retired_inquiries;

		DROP TABLE pg_temp.retired_inquiries, pg_temp.retired_onboarding, pg_temp.retired_open_apps, pg_temp.retired_return_apps, pg_temp.retired_return_links;
		""";

	protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(CloseOwnerJourneysSql);

	protected override void Down(MigrationBuilder migrationBuilder)
	{
		// System retirement is audited and must never reopen former owner journeys.
	}
}
