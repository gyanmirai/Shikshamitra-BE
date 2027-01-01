"""Called only by protection-recovery.py inside its disposable database cluster."""

from datetime import datetime, timedelta, timezone
import json
from pathlib import Path
import secrets
import subprocess
import sys
from uuid import uuid4


def exercise(psql, env, work):
    monitor = Path(__file__).resolve().parents[1] / "deployment" / "check-security-signals.py"
    school, other, actor, colleague = (uuid4() for _ in range(4))
    password = secrets.token_hex(24)

    def seed(statement):
        subprocess.run([psql, "-Xqw", "-d", "postgres", "-v", "ON_ERROR_STOP=1"],
                       env=env, input=statement, text=True, check=True)

    seed(f"""
        CREATE ROLE observer LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}';
        CREATE TABLE "AbpAuditLogs" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "UserId" uuid,
            "ExecutionTime" timestamptz, "HttpStatusCode" integer, "Url" text);
        CREATE TABLE "AbpAuditLogActions" ("TenantId" uuid, "AuditLogId" uuid,
            "ServiceName" text, "MethodName" text, "Parameters" text);
        CREATE TABLE "HR_AuditEvents" ("TenantId" uuid, "ActorUserId" uuid,
            "Action" text, "OccurredAt" timestamptz, "ContextJson" text);
        GRANT SELECT ("Id","TenantId","UserId","ExecutionTime","HttpStatusCode") ON "AbpAuditLogs" TO observer;
        GRANT SELECT ("TenantId","AuditLogId","ServiceName","MethodName") ON "AbpAuditLogActions" TO observer;
        GRANT SELECT ("TenantId","ActorUserId","Action","OccurredAt") ON "HR_AuditEvents" TO observer;
    """)
    service = work / "pg_service.conf"
    service.write_text("[monitor]\nuser=observer\ndbname=postgres\n", encoding="ascii")
    backup = work / "backup.json"
    settings = dict(env, PGSERVICE="monitor", PGSERVICEFILE=str(service), PGPASSWORD=password,
                    MONITOR_SCOPE=str(school), MONITOR_WINDOW_MINUTES="10", MONITOR_EXPORT_LIMIT="3",
                    MONITOR_BACKUP_FILE=str(backup), MONITOR_BACKUP_MAX_MINUTES="90")
    checks = 0

    def expect(code, *signals, **changes):
        nonlocal checks
        result = subprocess.run([sys.executable, str(monitor)], env={**settings, **changes},
                                text=True, capture_output=True, timeout=20)
        expected = json.dumps({"signals": sorted(signals)})
        if result.returncode != code or result.stdout.strip() != expected or result.stderr:
            raise RuntimeError(f"Unexpected status or non-redacted output in monitor case {checks + 1}")
        checks += 1

    def record(status, age):
        completed = datetime.now(timezone.utc) - timedelta(minutes=age)
        backup.write_text(json.dumps({"status": status, "completed_utc": completed.strftime("%Y-%m-%dT%H:%M:%SZ")}),
                          encoding="ascii")

    def action(tenant, user, service_name, method, status=200, minutes=0):
        log = uuid4()
        scope = f"'{tenant}'" if tenant else "NULL"
        seed(f"""
            INSERT INTO "AbpAuditLogs" VALUES ('{log}', {scope}, '{user}',
                now() - make_interval(mins => {minutes}), {status}, 'private');
            INSERT INTO "AbpAuditLogActions" VALUES ({scope}, '{log}', '{service_name}', '{method}', 'private');
        """)

    expect(2, "backup_check_unavailable", "audit_silent")
    record("success", 3)
    action(other, actor, "SchoolIdentityRoleAppService", "CreateAsync")
    action(school, actor, "UserScopeAppService", "RevokeScopeAsync", minutes=11)
    action(school, actor, "StudentReportExport", "Released", minutes=-15)
    expect(1, "audit_silent")
    action(school, actor, "StudentReportExport", "Generated")
    action(school, actor, "StudentReportExport", "Released")
    action(school, actor, "TransportReportExport", "Released")
    action(school, colleague, "TransportReportExport", "Released")
    action(other, actor, "TransportReportExport", "Released")
    action(school, actor, "ShikshaMitra.Controllers.TenantSettings.InstituteReportController", "Download", 403)
    expect(0)
    expect(1, "privilege_activity", MONITOR_SCOPE=str(other))
    expect(1, "audit_silent", MONITOR_SCOPE="host")
    action(None, actor, "Volo.Abp.Identity.IdentityUserAppService", "UpdateRolesAsync")
    expect(1, "privilege_activity", MONITOR_SCOPE="host")
    seed(f"""INSERT INTO "HR_AuditEvents" VALUES
        ('{school}', '{actor}', 'report_file_released', now(), 'private')""")
    expect(1, "export_burst")
    action(school, actor, "ShikshaMitra.Controllers.HR.Payroll.SalarySlips.PayslipDocumentController", "GetPdfAsync")
    expect(1, "export_burst", MONITOR_EXPORT_LIMIT="4")
    action(school, actor, "ShikshaMitra.Security.Permissions.ShikshaMitraPermissionAppService", "UpdateUserOverridesAsync")
    expect(1, "privilege_activity", "export_burst")
    seed(f"""INSERT INTO "HR_AuditEvents" VALUES
        ('{school}', NULL, 'settlement_export_released', now(), 'private')""")
    expect(1, "privilege_activity", "export_burst", "unattributed_export")
    record("failed", 5)
    expect(1, "privilege_activity", "backup_failed", MONITOR_SCOPE="host")
    expect(2, "audit_check_unavailable", "backup_failed", MONITOR_SCOPE="invalid")
    record("success", 91)
    expect(1, "privilege_activity", "backup_stale", MONITOR_SCOPE="host")
    record("success", -60)
    expect(2, "privilege_activity", "backup_check_unavailable", MONITOR_SCOPE="host")
    backup.write_text('{"status":"failed","status":"success","completed_utc":"private"}', encoding="ascii")
    expect(2, "privilege_activity", "backup_check_unavailable", MONITOR_SCOPE="host")
    record("success", 1)
    seed('REVOKE SELECT ("Action") ON "HR_AuditEvents" FROM observer')
    expect(2, "audit_check_unavailable")
    print(f"Security signals: {checks} isolated monitor cases passed.")

    role, suspended, deleted, outsider, host = (uuid4() for _ in range(5))
    seed(f"""
        CREATE TABLE "AbpUsers" ("Id" uuid PRIMARY KEY, "TenantId" uuid, "IsActive" boolean,
            "IsDeleted" boolean, "TwoFactorEnabled" boolean, "Email" text);
        CREATE TABLE "AbpUserRoles" ("TenantId" uuid, "UserId" uuid, "RoleId" uuid);
        INSERT INTO "AbpUsers" VALUES
            ('{actor}', '{school}', TRUE, FALSE, TRUE, 'private'),
            ('{colleague}', '{school}', TRUE, FALSE, FALSE, 'private'),
            ('{suspended}', '{school}', FALSE, FALSE, TRUE, 'private'),
            ('{deleted}', '{school}', TRUE, TRUE, TRUE, 'private'),
            ('{outsider}', '{other}', TRUE, FALSE, TRUE, 'private'),
            ('{host}', NULL, TRUE, FALSE, FALSE, 'private');
        INSERT INTO "AbpUserRoles" VALUES
            ('{school}', '{actor}', '{role}'),
            ('{other}', '{colleague}', '{role}'),
            ('{other}', '{outsider}', '{role}');
        GRANT SELECT ("Id","TenantId","IsActive","IsDeleted","TwoFactorEnabled") ON "AbpUsers" TO observer;
        GRANT SELECT ("TenantId","UserId","RoleId") ON "AbpUserRoles" TO observer;
    """)
    inventory = monitor.with_name("account-coverage.sql")
    cases = (
        (str(school), "all", "3|1|1|1"),
        (str(other), "all", "1|0|1|0"),
        ("host", "all", "1|0|0|1"),
        (str(school), str(role), "1|0|1|0"),
        (str(other), str(role), "1|0|1|0"),
    )
    for scope, cohort, expected in cases:
        result = subprocess.run([psql, "-XqAtw", "-v", "ON_ERROR_STOP=1", "-v", f"scope={scope}",
                                 "-v", f"cohort={cohort}", "-f", str(inventory)], env=settings,
                                text=True, capture_output=True, timeout=10)
        if result.returncode != 0 or result.stdout.strip() != expected or result.stderr:
            raise RuntimeError("Account inventory returned unexpected counts or nonaggregate output.")
    for statement in ('SELECT "Email" FROM "AbpUsers"', 'UPDATE "AbpUsers" SET "IsActive" = FALSE'):
        result = subprocess.run([psql, "-XqAtw", "-v", "ON_ERROR_STOP=1", "-c", statement],
                                env=settings, text=True, capture_output=True, timeout=10)
        if result.returncode == 0 or result.stdout.strip():
            raise RuntimeError("Account inventory role received broader access than required.")
    print(f"Account inventory: {len(cases)} aggregate cases and 2 least-privilege checks passed.")
