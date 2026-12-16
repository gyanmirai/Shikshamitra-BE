"""Purge a shared-database school and recreate it through the host tenant API.

Requires Python 3.10+, psycopg[binary] 3.x and a PostgreSQL role that owns the
affected tables and can delete school records. Fill in the .env beside this
script, then run it with no arguments. Use --env-file for another local file.
Preview is the default. For apply, set RESET_MODE=apply, RESET_CONFIRM to the
exact school code and RESET_WRITERS_PAUSED=true after pausing school traffic,
jobs, workers and seeders. Apply deactivates the school through the host API.
The purge blocks writes to shared application tables. Keep the school offline
through verification and restart application instances to clear tenant caches.

The .env contains the Add Tenant details. The PostgreSQL password, host bearer
token and new admin password are entered at hidden prompts. Set
PG_PROMPT_PASSWORD=false to use libpq credentials, for example a password file.
If creation fails after purge commits, confirm that the school code is absent
and set RESET_MODE=recreate. The original CLI flags and JSON profile still work.

The scope is live PostgreSQL rows. Historical backups, logs and provider copies
have their own retention. The script refuses an unfamiliar schema or dependency.
"""

import argparse
from collections import defaultdict
from dataclasses import dataclass
from getpass import getpass
import json
from pathlib import Path
import re
import sys
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener
from uuid import UUID

import psycopg
from psycopg import sql


DDVS = UUID("11111111-1111-1111-1111-111111111111")
SHARED_TABLES = set("""
AbpClaimTypes AbpFeatureGroups AbpFeatures AbpPermissionGroups AbpPermissions
AbpSettingDefinitions AppAdmissionCrmPlatformPresets HR_DashboardRefreshRuns
OpenIddictApplications OpenIddictScopes
__EFMigrationsHistory
""".split())
SPECIAL_KEYS = {
    "AbpTenants": ("Id",),
    "AbpLinkUsers": ("SourceTenantId", "TargetTenantId"),
    "AbpAuditLogs": ("ImpersonatorTenantId",),
    "AbpEntityChanges": ("EntityTenantId",),
    "TenantStatusChanges": ("TargetTenantId",),
    "AppAdmissionCrmPlatformSupportSessions": ("TargetTenantId",),
    "AppAdmissionApplicationNumberCounters": ("StoredTenantId",),
    "AppAdmissionApplicationNumberingRules": ("StoredTenantId",),
    "AppAdmissionReferenceSequences": ("StoredTenantId",),
    "Finance_FinanceReceiptNumberSequences": ("StoredTenantId",),
}
PARENT_LINKS = {
    "AbpAuditLogActions": ("AbpAuditLogs", "AuditLogId"),
    "AbpBlobs": ("AbpBlobContainers", "ContainerId"),
    "AbpEntityChanges": ("AbpAuditLogs", "AuditLogId"),
    "AbpEntityPropertyChanges": ("AbpEntityChanges", "EntityChangeId"),
    "AbpRoleClaims": ("AbpRoles", "RoleId"),
    "AbpUserClaims": ("AbpUsers", "UserId"),
    "AbpUserLogins": ("AbpUsers", "UserId"),
    "AbpUserOrganizationUnits": ("AbpUsers", "UserId"),
    "AbpUserRoles": ("AbpUsers", "UserId"),
    "AbpUserTokens": ("AbpUsers", "UserId"),
    "OpenIddictTokens": ("OpenIddictAuthorizations", "AuthorizationId"),
    "AppAdmissionFormFields": ("AppAdmissionFormDefinitions", "FormDefinitionId"),
    "AppAdmissionFormSections": ("AppAdmissionFormDefinitions", "FormDefinitionId"),
    "AppAdmissionWorkflowStages": ("AppAdmissionWorkflowDefinitions", "WorkflowDefinitionId"),
    "AppAdmissionWorkflowTransitions": ("AppAdmissionWorkflowDefinitions", "WorkflowDefinitionId"),
    "AppEmployeePayrollComponents": ("AppEmployees", "EmployeeId"),
    "AppEmployeePayrollDetails": ("AppEmployees", "EmployeeId"),
    "AppGroupEmployeeRules": ("AppGroups", "GroupId"),
    "AppGroupMembers": ("AppGroups", "GroupId"),
    "AppGroupStudentRules": ("AppGroups", "GroupId"),
    "AppIncomeCategoryTags": ("Finance_TransactionCategories", "TransactionCategoryId"),
    "AppLibraryShelves": ("AppLibrarySections", "SectionId"),
    "AppTransactionCategoryTags": ("Finance_Transactions", "TransactionId"),
    "Finance_CashCommands": ("Finance_CashCollections", "CashCollectionId"),
    "Finance_CashDepositCredits": ("Finance_CashDeposits", "CashDepositId"),
    "Finance_CashDeposits": ("Finance_CashCollections", "CashCollectionId"),
    "Finance_CashExpenses": ("Finance_CashCollections", "CashCollectionId"),
    "Finance_ConcessionTypeDocumentFormats": ("Finance_ConcessionTypeDocuments", "ConcessionTypeDocumentId"),
    "Finance_ConcessionTypeDocuments": ("Finance_ConcessionTypes", "ConcessionTypeId"),
    "Finance_FeeAdjustmentSourceLines": ("Finance_FeeAdjustmentRequests", "FeeAdjustmentRequestId"),
    "Finance_FeeAdjustmentTargetAllocations": ("Finance_FeeAdjustmentRequests", "FeeAdjustmentRequestId"),
    "Finance_FeeRefundLines": ("Finance_FeeRefundRequests", "FeeRefundRequestId"),
    "Finance_FeeRefundReservations": ("Finance_FeeRefundRequests", "FeeRefundRequestId"),
    "Finance_FeeRefundSettlements": ("Finance_FeeRefundRequests", "FeeRefundRequestId"),
    "Finance_JournalLines": ("Finance_JournalEntries", "JournalEntryId"),
    "Finance_PaymentTermInstallments": ("Finance_PaymentTermVersions", "PaymentTermVersionId"),
    "academic_AllocatedTeachers": ("academic_TeacherSubjectAllocations", "TeacherSubjectAllocationId"),
    "academic_ChapterProgressLogs": ("academic_Divisions", "DivisionId"),
    "academic_ChapterProgresses": ("academic_Divisions", "DivisionId"),
    "academic_ElectiveGroupComponents": ("academic_ElectiveGroups", "ElectiveGroupId"),
    "academic_ExamDivisions": ("academic_Exams", "ExamId"),
    "academic_ExamSubjectDivisions": ("academic_ExamSubjects", "ExamSubjectId"),
    "academic_ExamSubjects": ("academic_Exams", "ExamId"),
    "academic_Floors": ("academic_Buildings", "BuildingId"),
    "academic_GradeRanges": ("academic_GradingScales", "GradingScaleId"),
    "academic_LectureSlotTimeSlots": ("academic_LectureSlotGroups", "LectureSlotGroupId"),
    "academic_QuestionAttachments": ("academic_QuestionBankItems", "QuestionBankItemId"),
    "academic_QuestionOptions": ("academic_QuestionBankItems", "QuestionBankItemId"),
    "academic_QuestionPaperBlueprintBloomRules": ("academic_QuestionPaperBlueprints", "QuestionPaperBlueprintId"),
    "academic_QuestionPaperBlueprintChapterRules": ("academic_QuestionPaperBlueprints", "QuestionPaperBlueprintId"),
    "academic_QuestionPaperBlueprintDifficultyRules": ("academic_QuestionPaperBlueprints", "QuestionPaperBlueprintId"),
    "academic_QuestionPaperQuestions": ("academic_QuestionPapers", "QuestionPaperId"),
    "academic_QuestionPaperSections": ("academic_QuestionPapers", "QuestionPaperId"),
    "academic_QuestionTags": ("academic_QuestionBankItems", "QuestionBankItemId"),
    "academic_QuestionUsageLogs": ("academic_QuestionBankItems", "QuestionBankItemId"),
    "academic_TeacherSubjectAllocations": ("academic_Divisions", "DivisionId"),
    "academic_TimetableSlotSubjects": ("academic_TimetableSlots", "TimetableSlotId"),
    "academic_TimetableSlots": ("academic_Timetables", "TimetableId"),
}
FRAMEWORK_RULES = {
    "AbpFeatureValues": '''r."ProviderName" = 'T' AND lower(r."ProviderKey") = %s::text''',
    "AbpSettings": '''(r."ProviderName" = 'T' AND lower(r."ProviderKey") = %s::text)
        OR (r."ProviderName" = 'U' AND lower(r."ProviderKey") IN (SELECT id FROM reset_users))''',
    "AbpBackgroundJobs": '''EXISTS (SELECT 1 FROM jsonb_each_text(r."JobArgs"::jsonb) AS arg
        WHERE lower(arg.key) = 'tenantid' AND lower(arg.value) = %s::text)''',
    "AbpSecurityLogs": 'r."UserId"::text IN (SELECT id FROM reset_users)',
    "AbpSessions": 'r."UserId"::text IN (SELECT id FROM reset_users)',
    "OpenIddictAuthorizations": 'lower(r."Subject") IN (SELECT id FROM reset_users)',
    "OpenIddictTokens": 'lower(r."Subject") IN (SELECT id FROM reset_users)',
}
EVIDENCE_TRIGGERS = set("""
TR_Finance_ConcessionReversals_Immutable TR_AppLibraryCopyEvents_ImmutableRows
TR_AppLibraryLoanCommands_ImmutableRows TR_AppLibraryLoanEvents_ImmutableRows
TR_AppLibraryReservationEvents_ImmutableRows TR_Finance_ExternalReceivableSourceLinks_ImmutableRows
TR_Finance_ExternalReceivableCommands_ImmutableRows TR_LibraryTypedEvidence_NoUpdateDelete
TR_FinanceWaiverRequest_Evidence TR_LibraryReceiving_Immutable
TR_AppLibraryStockVerificationSession_Retain TR_AppLibraryStockVerificationBaseline_AppendOnly
TR_AppLibraryStockVerificationObservation_AppendOnly TR_AppLibraryStockVerificationDecision_AppendOnly
TR_AppLibraryStockVerificationCommand_AppendOnly TR_AppLibraryStockVerificationResult_AppendOnly
TR_AppLibraryStockImportBatches_Keep TR_AppLibraryStockImportRows_Keep
sm_keep_custody_handoff sm_keep_custody_receipt sm_keep_custody_item
sm_keep_transfer_header sm_keep_transfer_receipt sm_keep_transfer_item
sm_keep_transfer_destination sm_keep_reservation_pickup_site
""".split())
PROFILE_LIMITS = {
    "instituteName": 256, "email": 256, "contactNumber": 32, "address1": 256,
    "address2": 256, "address3": 256, "city": 128, "state": 128, "country": 128,
    "postalCode": 20, "adminEmailAddress": 256,
}
PROFILE_ENV = {
    "instituteName": "SCHOOL_INSTITUTE_NAME", "email": "SCHOOL_CONTACT_EMAIL",
    "contactNumber": "SCHOOL_CONTACT_NUMBER", "address1": "SCHOOL_ADDRESS_1",
    "address2": "SCHOOL_ADDRESS_2", "address3": "SCHOOL_ADDRESS_3", "city": "SCHOOL_CITY",
    "state": "SCHOOL_STATE", "country": "SCHOOL_COUNTRY", "postalCode": "SCHOOL_POSTAL_CODE",
    "adminEmailAddress": "SCHOOL_ADMIN_EMAIL",
}
PG_ENV = {"PGHOST": "host", "PGPORT": "port", "PGDATABASE": "dbname", "PGUSER": "user",
          "PGSSLMODE": "sslmode", "PGSSLROOTCERT": "sslrootcert", "PGPASSFILE": "passfile"}
RESET_ENV = set("""
RESET_MODE RESET_TENANT_ID RESET_SCHOOL_CODE RESET_API RESET_CONFIRM RESET_WRITERS_PAUSED
RESET_DDVS_SEEDER_DISABLED PG_PROMPT_PASSWORD
""".split()) | PG_ENV.keys() | set(PROFILE_ENV.values())
REQUIRED_TABLES = {"AbpTenants", "AbpTenantConnectionStrings", "AbpUsers", "AppInstituteSetupProgress"}


class ResetError(Exception):
    pass


@dataclass(frozen=True)
class Table:
    oid: int
    name: str
    columns: frozenset

    @property
    def identifier(self):
        return sql.Identifier("public", self.name)


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def api_request(base, token, path, payload=None, method=None):
    headers = {"Authorization": f"Bearer {token}", "Accept": "application/json"}
    data = None
    if payload is not None:
        data = json.dumps(payload).encode()
        headers["Content-Type"] = "application/json"
    try:
        request = Request(base + path, data, headers, method=method)
        with build_opener(NoRedirect()).open(request, timeout=40) as result:
            body = json.load(result)
            if not isinstance(body, dict):
                raise ValueError("Expected a JSON object")
            return body
    except HTTPError as exc:
        raise ResetError(f"Host API {path} returned HTTP {exc.code}.") from exc
    except (URLError, TimeoutError, ValueError) as exc:
        raise ResetError(f"The host API response for {path} could not be verified.") from exc


def validate_profile(profile):
    if not isinstance(profile, dict) or profile.keys() - PROFILE_LIMITS.keys():
        raise ResetError("The profile must contain only the documented Add Tenant fields.")
    for field, limit in PROFILE_LIMITS.items():
        value = profile.get(field, "")
        if not isinstance(value, str) or len(value.strip()) > limit:
            raise ResetError(f"Invalid profile field {field}.")
        profile[field] = value.strip()
        if not profile[field] and field not in ("address2", "address3"):
            raise ResetError(f"Missing profile field {field}.")
    for field in ("email", "adminEmailAddress"):
        if not re.fullmatch(r"[^\s@]+@[^\s@]+", profile[field]):
            raise ResetError(f"Invalid profile field {field}.")
    return profile


def validate_password(config, password):
    try:
        values = config["setting"]["values"]
        prefix = "Abp.Identity.Password."
        length = values[prefix + "RequiredLength"]
        unique = values[prefix + "RequiredUniqueChars"]
        patterns = {
            "RequireLowercase": r"[a-z]", "RequireUppercase": r"[A-Z]",
            "RequireDigit": r"[0-9]", "RequireNonAlphanumeric": r"[^a-zA-Z0-9]",
        }
        flags = {name: values[prefix + name].lower() for name in patterns}
        if not length.isdecimal() or not unique.isdecimal() or set(flags.values()) - {"true", "false"}:
            raise ValueError("Invalid password settings")
    except (KeyError, TypeError, AttributeError, ValueError) as exc:
        raise ResetError("The host password policy could not be verified.") from exc

    missing_character = any(flags[name] == "true" and not re.search(pattern, password)
                            for name, pattern in patterns.items())
    if len(password) < max(8, int(length)) or len(set(password)) < int(unique) or missing_character:
        raise ResetError("The new admin password does not meet the host password policy.")


def inspect_tables(cur):
    cur.execute("""
        SELECT c.oid, c.relname, array_agg(a.attname::text ORDER BY a.attnum),
               c.relkind, c.relispartition, c.relhasrules,
               EXISTS (SELECT 1 FROM pg_inherits i WHERE c.oid IN (i.inhrelid, i.inhparent))
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
        WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'f', 'm')
        GROUP BY c.oid ORDER BY c.relname
    """)
    tables = {}
    for oid, name, columns, kind, partition, rules, inheritance in cur.fetchall():
        if kind != "r" or partition or rules or inheritance:
            raise ResetError(f"Unsupported table layout for {name}.")
        tables[name] = Table(oid, name, frozenset(columns))
        reviewed = name in SHARED_TABLES | SPECIAL_KEYS.keys() | PARENT_LINKS.keys() | FRAMEWORK_RULES.keys()
        if "TenantId" not in columns and not reviewed:
            raise ResetError(f"No tenant ownership rule for {name}.")
        if name in SPECIAL_KEYS and not set(columns) & {"TenantId", *SPECIAL_KEYS[name]}:
            raise ResetError(f"Missing tenant ownership column for {name}.")
        if any("tenantid" in column.lower() and column not in {"TenantId", *SPECIAL_KEYS.get(name, ())}
               for column in columns):
            raise ResetError(f"Unreviewed tenant reference column in {name}.")
    if missing := REQUIRED_TABLES - tables.keys():
        raise ResetError("Missing required tables: " + ", ".join(sorted(missing)))
    return tables


def stage_rows(cur, table, predicate, params=()):
    cur.execute(sql.SQL("""
        INSERT INTO reset_rows (relation, row_tid)
        SELECT %s, r.ctid FROM {} r WHERE {} ON CONFLICT DO NOTHING
    """).format(table.identifier, predicate), (table.oid, *params))
    return cur.rowcount


def stage_plan(cur, tables, target):
    for table in tables.values():
        keys = sorted(table.columns & {"TenantId", *SPECIAL_KEYS.get(table.name, ())})
        if keys:
            predicate = sql.SQL(" OR ").join(sql.SQL("r.{} = %s").format(sql.Identifier(key)) for key in keys)
            stage_rows(cur, table, predicate, (target,) * len(keys))

    cur.execute('INSERT INTO reset_users SELECT "Id"::text FROM public."AbpUsers" WHERE "TenantId" = %s ON CONFLICT DO NOTHING', (target,))
    for name, rule in FRAMEWORK_RULES.items():
        if name in tables:
            stage_rows(cur, tables[name], sql.SQL(rule), (target,) if "%s" in rule else ())

    if "AbpAuditLogs" in tables:
        references = ['r."UserId"::text IN (SELECT id FROM reset_users)',
                      'r."ImpersonatorUserId"::text IN (SELECT id FROM reset_users)',
                      '''strpos(lower(split_part(r."Url", '?', 1)), '/tenants/' || %s::text) > 0''']
        stage_rows(cur, tables["AbpAuditLogs"], sql.SQL(" OR ".join(references)), (target,))
    if "AbpEntityChanges" in tables and "AbpAuditLogs" in tables:
        stage_rows(cur, tables["AbpAuditLogs"], sql.SQL('''EXISTS (
            SELECT 1 FROM public."AbpEntityChanges" e WHERE e."AuditLogId" = r."Id"
              AND e."EntityTypeFullName" = 'Volo.Abp.TenantManagement.Tenant'
              AND lower(e."EntityId") = %s::text)'''), (target,))

    # A parent link grants ownership only for the child tables listed above.
    while True:
        changed = 0
        for child, (parent, field) in PARENT_LINKS.items():
            if child not in tables:
                continue
            if parent not in tables or field not in tables[child].columns:
                raise ResetError(f"Unknown ownership link for {child}.{field}.")
            predicate = sql.SQL('''EXISTS (SELECT 1 FROM {} p JOIN reset_rows m
                ON m.relation = %s AND m.row_tid = p.ctid WHERE p."Id" = r.{})''').format(
                tables[parent].identifier, sql.Identifier(field))
            changed += stage_rows(cur, tables[child], predicate, (tables[parent].oid,))
        if not changed:
            break

    for name in sorted((SPECIAL_KEYS.keys() | PARENT_LINKS.keys() | FRAMEWORK_RULES.keys()) & tables.keys()):
        table = tables[name]
        if "TenantId" not in table.columns:
            continue
        cur.execute(sql.SQL('''SELECT EXISTS (SELECT 1 FROM {} r JOIN reset_rows m
            ON m.relation = %s AND m.row_tid = r.ctid
            WHERE r."TenantId" IS NOT NULL AND r."TenantId" <> %s)''').format(table.identifier), (table.oid, target))
        if cur.fetchone()[0]:
            raise ResetError(f"The ownership rules reach another school in {table.name}.")

    cur.execute("SELECT relation, count(*) FROM reset_rows GROUP BY relation")
    return dict(cur.fetchall())


def delete_order(cur, tables, counts):
    by_oid = {table.oid: table for table in tables.values()}
    cur.execute("""
        SELECT c.conrelid, c.confrelid, c.conname, c.confdeltype,
            array_agg(a.attname::text ORDER BY k.ord), array_agg(b.attname::text ORDER BY k.ord)
        FROM pg_constraint c
        CROSS JOIN LATERAL unnest(c.conkey, c.confkey) WITH ORDINALITY k(child, parent, ord)
        JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = k.child
        JOIN pg_attribute b ON b.attrelid = c.confrelid AND b.attnum = k.parent
        WHERE c.contype = 'f' AND c.confrelid = ANY(%s::oid[])
        GROUP BY c.oid
    """, (list(counts),))
    dependencies = defaultdict(set)
    side_effecting = set()
    for child, parent, name, action, child_keys, parent_keys in cur.fetchall():
        if child not in by_oid:
            raise ResetError(f"Foreign key {name} reaches outside the reviewed schema.")
        equality = sql.SQL(" AND ").join(sql.SQL("c.{} = p.{}").format(sql.Identifier(a), sql.Identifier(b))
                                        for a, b in zip(child_keys, parent_keys))
        cur.execute(sql.SQL('''SELECT EXISTS (SELECT 1 FROM {} p JOIN reset_rows pm
            ON pm.relation = %s AND pm.row_tid = p.ctid JOIN {} c ON {}),
            EXISTS (SELECT 1 FROM {} p JOIN reset_rows pm ON pm.relation = %s AND pm.row_tid = p.ctid
            JOIN {} c ON {} LEFT JOIN reset_rows cm ON cm.relation = %s AND cm.row_tid = c.ctid
            WHERE cm.row_tid IS NULL)''').format(by_oid[parent].identifier, by_oid[child].identifier, equality,
                                               by_oid[parent].identifier, by_oid[child].identifier, equality),
                    (parent, parent, child))
        linked, outside = cur.fetchone()
        if outside:
            raise ResetError(f"Foreign key {name} reaches records outside the purge in {by_oid[child].name}.")
        if linked and child != parent:
            dependencies[parent].add(child)
            if action not in ("a", "r"):
                side_effecting.add((parent, child))

    remaining = set(counts)
    tenant = tables["AbpTenants"].oid
    order = []
    while remaining:
        available = {oid for oid in remaining if not dependencies[oid] & remaining}
        if remaining - {tenant}:
            available.discard(tenant)
        if not available:
            component = closed_cycle(dependencies, remaining, tenant)
            if any(parent in component and child in component for parent, child in side_effecting):
                raise ResetError("A foreign-key cycle has cascading side effects and needs review.")
            order.append(tuple(sorted((by_oid[oid] for oid in component), key=lambda table: table.name)))
            remaining -= component
            continue
        order.extend((by_oid[oid],) for oid in sorted(available, key=lambda oid: by_oid[oid].name))
        remaining -= available
    return order


def closed_cycle(dependencies, remaining, tenant):
    def reachable(start):
        visited = {start}
        pending = [start]
        while pending:
            edges = (dependencies[pending.pop()] & remaining) - visited
            visited.update(edges)
            pending.extend(edges)
        return visited

    for start in sorted(remaining - {tenant}):
        downstream = reachable(start)
        if tenant not in downstream and all(start in reachable(oid) for oid in downstream):
            return downstream
    raise ResetError("Cannot resolve the foreign-key dependency on the tenant record.")


def delete_triggers(cur, order):
    cur.execute("""
        SELECT tgrelid, tgname, tgenabled FROM pg_trigger
        WHERE NOT tgisinternal AND tgtype::integer & 8 <> 0
          AND tgenabled IN ('O', 'A') AND tgrelid = ANY(%s::oid[])
        ORDER BY tgname
    """, ([table.oid for table in order],))
    triggers = defaultdict(list)
    for oid, name, enabled in cur.fetchall():
        if name not in EVIDENCE_TRIGGERS:
            raise ResetError(f"Unreviewed delete trigger {name}.")
        triggers[oid].append((name, enabled))
    return triggers


def delete_batch(cur, batch, counts, triggers):
    for table in batch:
        for trigger, _ in triggers[table.oid]:
            cur.execute(sql.SQL("ALTER TABLE {} DISABLE TRIGGER {}").format(table.identifier, sql.Identifier(trigger)))

    statements = []
    totals = []
    # RESTRICT and NO ACTION constraints check a cyclic group after the statement has deleted every member.
    for index, table in enumerate(batch):
        alias = sql.Identifier(f"deleted_{index}")
        statements.append(sql.SQL('''{} AS (DELETE FROM {} r USING reset_rows m
            WHERE m.relation = %s AND m.row_tid = r.ctid RETURNING 1)''').format(alias, table.identifier))
        totals.append(sql.SQL("(SELECT count(*) FROM {})").format(alias))
    cur.execute(sql.SQL("WITH {} SELECT {}").format(sql.SQL(", ").join(statements), sql.SQL(", ").join(totals)),
                tuple(table.oid for table in batch))
    actual = cur.fetchone()

    for table, deleted in zip(batch, actual):
        if deleted != counts[table.oid]:
            raise ResetError(f"Unexpected delete count for {table.name}.")
        cur.execute(sql.SQL('''SELECT EXISTS (SELECT 1 FROM {} r JOIN reset_rows m
            ON m.relation = %s AND m.row_tid = r.ctid)''').format(table.identifier), (table.oid,))
        if cur.fetchone()[0]:
            raise ResetError(f"Planned rows remain in {table.name}.")
        for trigger, enabled in triggers[table.oid]:
            enable = sql.SQL("ENABLE ALWAYS") if enabled == "A" else sql.SQL("ENABLE")
            cur.execute(sql.SQL("ALTER TABLE {} {} TRIGGER {}").format(table.identifier, enable, sql.Identifier(trigger)))


def purge(cur, args, host_tenant=None, host_user_id=None):
    cur.execute("SET LOCAL lock_timeout = '10s'")
    cur.execute("SET LOCAL statement_timeout = '10min'")
    cur.execute("SET LOCAL row_security = off")
    cur.execute("SET LOCAL search_path = pg_temp, pg_catalog")
    cur.execute("SELECT current_database(), current_setting('session_replication_role')")
    if cur.fetchone() != (args.database, "origin"):
        raise ResetError("Database name or replication role does not match the maintenance target.")
    if host_user_id:
        cur.execute('''SELECT EXISTS (SELECT 1 FROM public."AbpUsers"
            WHERE "Id" = %s AND "TenantId" IS NULL AND "IsActive" AND NOT "IsDeleted")''', (host_user_id,))
        if not cur.fetchone()[0]:
            raise ResetError("The API's host account was not found in this database.")
    tables = inspect_tables(cur)
    if args.mode == "apply":
        cur.execute(sql.SQL("LOCK TABLE {} IN SHARE ROW EXCLUSIVE MODE").format(
            sql.SQL(", ").join(table.identifier for table in tables.values())))
        if inspect_tables(cur) != tables:
            raise ResetError("The schema changed while acquiring maintenance locks.")
    cur.execute('''SELECT "Name", "ConcurrencyStamp", "IsDeleted" FROM public."AbpTenants" WHERE "Id" = %s''', (args.tenant_id,))
    tenant = cur.fetchone()
    if args.mode == "recreate":
        if tenant:
            raise ResetError("The old tenant still exists. Use preview or apply.")
    elif not tenant or tenant[0] != args.school_code:
        raise ResetError("Tenant GUID and school code do not match the database record.")
    elif host_tenant and (tenant[2] or tenant[1] != host_tenant.get("concurrencyStamp")):
        raise ResetError("The host API and database tenant versions do not match.")

    cur.execute('SELECT EXISTS (SELECT 1 FROM public."AbpTenantConnectionStrings" WHERE "TenantId" = %s)', (args.tenant_id,))
    if cur.fetchone()[0]:
        raise ResetError("This tenant has a custom database connection. This script handles shared-database tenants.")

    cur.execute("CREATE TEMP TABLE reset_rows (relation oid, row_tid tid, PRIMARY KEY (relation, row_tid)) ON COMMIT DROP")
    cur.execute("CREATE TEMP TABLE reset_users (id text PRIMARY KEY) ON COMMIT DROP")
    counts = stage_plan(cur, tables, args.tenant_id)
    if args.mode == "recreate":
        if counts:
            raise ResetError("Old tenant rows still exist. Creation alone would leave data behind.")
        cur.execute('SELECT EXISTS (SELECT 1 FROM public."AbpTenants" WHERE lower("Name") = lower(%s))', (args.school_code,))
        if cur.fetchone()[0]:
            raise ResetError("The school code is already present. Check whether creation already succeeded.")
        return

    order = delete_order(cur, tables, counts)
    selected = [table for batch in order for table in batch]
    triggers = delete_triggers(cur, selected)
    for table in sorted(selected, key=lambda item: item.name):
        print(f"{table.name}: {counts[table.oid]}")
    print(f"Total for {args.school_code} ({args.tenant_id}): {sum(counts.values())}")
    if args.mode != "apply":
        return

    cur.execute("SET CONSTRAINTS ALL IMMEDIATE")
    for batch in order:
        delete_batch(cur, batch, counts, triggers)

    cur.execute("TRUNCATE reset_rows")
    if stage_plan(cur, tables, args.tenant_id):
        raise ResetError("Records still match the old tenant. The purge was rolled back.")


def verify_recreated(cur, args, new_id, email):
    cur.execute('''SELECT EXISTS (
        SELECT 1 FROM public."AbpTenants" t
        JOIN public."AppInstituteSetupProgress" p ON p."TenantId" = t."Id"
        JOIN public."AbpUsers" u ON u."TenantId" = t."Id"
        JOIN public."AbpUserRoles" ur ON ur."UserId" = u."Id" AND ur."TenantId" = t."Id"
        JOIN public."AbpRoles" r ON r."Id" = ur."RoleId" AND r."TenantId" = t."Id"
        WHERE t."Id" = %s AND lower(t."Name") = lower(%s) AND NOT t."IsDeleted"
          AND r."NormalizedName" = 'ADMIN'
          AND lower(u."UserName") = 'admin' AND lower(u."Email") = lower(%s)
          AND u."IsActive" AND NOT u."IsDeleted" AND p."CurrentStep" = 0
          AND p."FurthestStep" = 0 AND p."CompletedAt" IS NULL AND NOT p."IsDeleted"
    )''', (new_id, args.school_code, email))
    if new_id == args.tenant_id or not cur.fetchone()[0]:
        raise ResetError("The API response did not match a fresh tenant and admin in the target database.")


def read_env(path):
    try:
        lines = path.read_text(encoding="utf-8-sig").splitlines()
    except FileNotFoundError as exc:
        raise ResetError(f"Tenant reset configuration was not found at {path}.") from exc
    values = {}
    for number, line in enumerate(lines, start=1):
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        name, separator, value = line.partition("=")
        name = name.strip()
        if not separator or name not in RESET_ENV or name in values:
            raise ResetError(f"Invalid, duplicate or unsupported setting in {path.name} at line {number}.")
        values[name] = value.strip()
    return values


def env_flag(values, name, default=False):
    value = values.get(name, str(default)).casefold()
    if value not in ("true", "false"):
        raise ResetError(f"{name} must be true or false.")
    return value == "true"


def tenant_from_host(args, token, path, response=None):
    tenant = response if response is not None else api_request(args.api, token, path)
    if (UUID(tenant["id"]) != args.tenant_id or tenant["name"] != args.school_code
            or not isinstance(tenant["isActive"], bool) or not tenant["concurrencyStamp"]):
        raise ResetError("The host API tenant does not match the selected school.")
    return tenant


def parse_args():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--env-file", type=Path, help="defaults to .env beside this script when no target flags are used")
    parser.add_argument("--mode", choices=("preview", "apply", "recreate"))
    parser.add_argument("--tenant-id", type=UUID, help="old tenant GUID")
    parser.add_argument("--school-code")
    parser.add_argument("--database", help="expected PostgreSQL database name")
    parser.add_argument("--api", help="API origin, with https outside localhost")
    parser.add_argument("--profile", type=Path, help="Add Tenant details JSON, excluding credentials")
    parser.add_argument("--confirm", help="type the exact school code to enable apply or recreate")
    parser.add_argument("--writers-paused", action="store_true", help="confirm the maintenance window is active")
    parser.add_argument("--ddvs-seeder-disabled", action="store_true", help="confirm the built-in DDVS seeder is disabled")
    args = parser.parse_args()
    args.connection = {}
    args.prompt_db_password = False
    args.env_profile = None
    env_path = args.env_file
    if not env_path and not (args.tenant_id or args.school_code or args.database):
        env_path = Path(__file__).with_name(".env")
    if env_path:
        values = read_env(env_path)
        missing = [name for name in ("PGHOST", "PGPORT", "PGDATABASE", "PGUSER") if not values.get(name)]
        if missing:
            parser.error("Fill in the database settings: " + ", ".join(missing) + ".")
        if args.tenant_id is None:
            try:
                args.tenant_id = UUID(values.get("RESET_TENANT_ID", ""))
            except ValueError:
                parser.error("Set RESET_TENANT_ID to the old tenant GUID.")
        args.mode = args.mode or values.get("RESET_MODE", "preview")
        if args.mode not in ("preview", "apply", "recreate"):
            parser.error("RESET_MODE must be preview, apply or recreate.")
        args.school_code = args.school_code or values.get("RESET_SCHOOL_CODE")
        args.database = args.database or values["PGDATABASE"]
        args.api = args.api or values.get("RESET_API")
        args.confirm = args.confirm or values.get("RESET_CONFIRM")
        args.writers_paused = args.writers_paused or env_flag(values, "RESET_WRITERS_PAUSED")
        args.ddvs_seeder_disabled = args.ddvs_seeder_disabled or env_flag(values, "RESET_DDVS_SEEDER_DISABLED")
        args.prompt_db_password = env_flag(values, "PG_PROMPT_PASSWORD", default=True)
        args.connection = {argument: values[name] for name, argument in PG_ENV.items() if values.get(name)}
        args.env_profile = {name: values.get(key, "") for name, key in PROFILE_ENV.items()}
    args.mode = args.mode or "preview"
    if not args.database:
        parser.error("Provide the expected database with --database or PGDATABASE in the .env file.")
    if not args.tenant_id or args.tenant_id.int == 0 or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_-]{0,63}", args.school_code or ""):
        parser.error("A nonzero tenant GUID and a valid school code are required.")
    if args.mode != "preview":
        if not (args.profile or args.env_profile) or not args.api or args.confirm != args.school_code or not args.writers_paused:
            parser.error("Apply and recreate require the API origin, school profile, exact school-code confirmation and paused writers.")
        if (args.tenant_id == DDVS or args.school_code.casefold() == "ddvs") and not args.ddvs_seeder_disabled:
            parser.error("DDVS requires --ddvs-seeder-disabled because its built-in tenant seeder can recreate old data.")
        origin = urlsplit(args.api)
        if not origin.hostname or origin.username or origin.password or origin.query or origin.fragment or origin.path not in ("", "/"):
            parser.error("--api must be an API origin without credentials or a path.")
        local = origin.hostname in ("127.0.0.1", "localhost", "::1")
        if origin.scheme != "https" and not (local and origin.scheme == "http"):
            parser.error("--api requires https outside localhost.")
        args.api = args.api.rstrip("/")
    return args


def main():
    purge_verified = False
    creation_attempted = False
    deactivation_attempted = False
    try:
        args = parse_args()
        host_tenant = None
        host_user_id = None
        if (args.mode != "preview" or args.prompt_db_password) and not sys.stdin.isatty():
            raise ResetError("Use an interactive terminal for the hidden credential prompts.")
        if args.mode != "preview":
            profile = json.loads(args.profile.read_text(encoding="utf-8-sig")) if args.profile else args.env_profile
            payload = validate_profile(profile)
            token = getpass("Platform administrator bearer token: ").strip()
            password = getpass("New school admin password: ")
            if not token or not 8 <= len(password) <= 128 or password != getpass("Confirm new admin password: "):
                raise ResetError("A host token and a matching admin password of 8–128 characters are required.")
            payload.update(name=args.school_code, adminPassword=password)
            session = api_request(args.api, token, "/api/host/session-context")
            if session.get("accountMode") != "host" or session.get("tenantId") is not None or not session.get("canCreateTenants"):
                raise ResetError("The host identity must have permission to create tenants.")
            config = api_request(args.api, token, "/api/abp/application-configuration?includeLocalizationResources=false")
            validate_password(config, password)
            host_user_id = UUID(config["currentUser"]["id"])
            if args.mode == "apply":
                tenant_path = f"/api/host/tenants/{args.tenant_id}"
                host_tenant = tenant_from_host(args, token, tenant_path)
                if host_tenant["isActive"] and not session.get("canManageTenantStatus"):
                    raise ResetError("The host identity must have permission to deactivate the school.")

        if args.prompt_db_password:
            args.connection["password"] = getpass("PostgreSQL password: ")

        with psycopg.connect(connect_timeout=10, autocommit=True, **args.connection) as conn:
            if host_tenant and host_tenant["isActive"]:
                preview_args = argparse.Namespace(**{**vars(args), "mode": "preview"})
                with conn.transaction(force_rollback=True), conn.cursor() as cur:
                    cur.execute("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ")
                    purge(cur, preview_args, host_tenant, host_user_id)
                deactivation_attempted = True
                status = api_request(args.api, token, tenant_path + "/status", {
                    "isActive": False, "reason": "School reset requested by the platform administrator.",
                    "concurrencyStamp": host_tenant["concurrencyStamp"],
                }, method="PUT")
                host_tenant = tenant_from_host(args, token, tenant_path, status)
                if host_tenant["isActive"]:
                    raise ResetError("The host API did not confirm deactivation.")
                print("School deactivated. Starting the purge.", flush=True)
            with conn.transaction(force_rollback=args.mode != "apply"), conn.cursor() as cur:
                if args.mode != "apply":
                    cur.execute("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ")
                purge(cur, args, host_tenant, host_user_id)
                purge_verified = args.mode == "apply"
            if args.mode == "preview":
                print("Preview complete. No tenant data changed.")
                return 0
            if purge_verified:
                print("Old tenant purge committed. Creating the replacement school.", flush=True)
            creation_attempted = True
            result = api_request(args.api, token, "/api/host/tenants", payload)
            new_id = UUID(result["id"])
            with conn.cursor() as cur:
                verify_recreated(cur, args, new_id, payload["adminEmailAddress"])
            print(f"Recreated {args.school_code} as {new_id}. The admin is ready for Initial Setup.")
            return 0
    except (ResetError, psycopg.Error, OSError, ValueError, KeyError, TypeError, KeyboardInterrupt) as exc:
        if isinstance(exc, ResetError):
            detail = str(exc)
        elif isinstance(exc, psycopg.Error):
            detail = f"PostgreSQL operation failed (SQLSTATE {exc.sqlstate or 'unavailable'})."
        else:
            detail = type(exc).__name__
        print(detail, file=sys.stderr)
        if purge_verified or creation_attempted:
            print("Check the tenant list before retrying. If the school code is absent, use recreate mode.", file=sys.stderr)
        elif deactivation_attempted:
            print("Check the school status in the host tenant list before retrying. No purge committed.", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
