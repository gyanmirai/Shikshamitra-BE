"""Run Student, HR and statutory migrations and logical restores on disposable PostgreSQL."""

import argparse
import os
from pathlib import Path
import runpy
import secrets
import socket
import subprocess
import tempfile
import xml.etree.ElementTree as ET


REQUIRED_MIGRATION_TESTS = (
    "StudentProtectionMigration_Tests.Protected_migration_preserves_existing_values_rebuilds_fingerprint_and_removes_sensitive_audit_values",
    "EmployeeProtectionMigration_Tests.Populated_upgrade_is_coordinated_transactional_and_preserves_protected_values",
    "HrStatutoryProtectionMigration_Tests.Populated_upgrade_requires_confirmation_and_encrypts_all_statutory_identifiers",
)


def check_migration_results(path):
    results = ET.parse(path).findall(".//{*}UnitTestResult")
    if any(result.get("outcome") != "Passed" for result in results):
        raise RuntimeError("All migration fixtures must run without skips.")
    names = [result.get("testName", "") for result in results]
    for case in REQUIRED_MIGRATION_TESTS:
        if sum(name == case or name.endswith("." + case) for name in names) != 1:
            raise RuntimeError(f"Expected one successful migration test for {case}.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--scratch", required=True, type=Path)
    parser.add_argument("--pg-bin", required=True, type=Path)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--report-retention-only", action="store_true",
                      help="Verify holds and expired HR report cleanup on isolated PostgreSQL.")
    mode.add_argument("--signals-only", action="store_true",
                      help="Exercise the read-only signal monitor on synthetic audit records.")
    mode.add_argument("--rls-only", action="store_true",
                        help="Run the isolated attendance row security pilot instead of the restore drills.")
    parser.add_argument("--ci-release", action="store_true",
                        help="Reuse the workflow's standard Release output.")
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[2]
    scratch = args.scratch.resolve(strict=True)
    project = "test/ShikshaMitra.HttpApi.Tests" if args.report_retention_only else "test/ShikshaMitra.EntityFrameworkCore.Tests"
    output = ["--configuration", "Release"] if args.ci_release else ["--artifacts-path", scratch / "dotnet"]
    if not args.ci_release and not args.signals_only:
        subprocess.run(["dotnet", "build", project, *output, "-m:2"], cwd=root, check=True)
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith("PG")}
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = str(sock.getsockname()[1])

    with tempfile.TemporaryDirectory(dir=scratch) as work:
        data = Path(work) / "cluster"
        password = secrets.token_hex(24)
        env.update(PATH=str(args.pg_bin.resolve(strict=True)) + os.pathsep + os.environ["PATH"],
                   PGHOST="127.0.0.1", PGPORT=port, PGUSER="drill", PGPASSWORD=password,
                   TEMP=work, TMP=work, TMPDIR=work, PROTECTION_RECOVERY_DRILL="1")

        def pg(tool):
            return args.pg_bin.resolve() / (tool + ".exe" if os.name == "nt" else tool)

        def run(tool, *arguments):
            subprocess.run([tool if tool == "dotnet" else pg(tool), *arguments],
                           cwd=root, env=env, check=True)

        pwfile = Path(work) / "init-password"
        pwfile.write_text(password + "\n", encoding="ascii")
        run("initdb", "-D", data, "-U", "drill", "--auth=scram-sha-256",
            "--pwfile", pwfile, "--encoding=UTF8", "--locale=C")
        pwfile.unlink()
        with (data / "postgresql.conf").open("a", encoding="ascii") as config:
            config.write("\nunix_socket_directories = ''\n")
        run("pg_ctl", "-D", data, "-l", Path(work) / "server.log",
            "-o", f"-h 127.0.0.1 -p {port}", "-w", "start")
        try:
            if args.report_retention_only:
                database = "reporting_tests_retention"
                run("createdb", database)
                env["HR_REPORTING_TEST_POSTGRES"] = (
                    f"Host=127.0.0.1;Port={port};Database={database};Username=drill;Password={password}")
                run("dotnet", "test", project, *output, "--no-build",
                    "--results-directory", work, "--logger", "trx;LogFileName=retention.trx",
                    "--filter", "FullyQualifiedName~HrReportingPostgres_Tests.Retention_|"
                    "FullyQualifiedName~HrReportingPostgres_Tests.Workbook_blocks_rollback_together_and_expire_with_the_run")
                result = ET.parse(Path(work) / "retention.trx").findall(".//{*}UnitTestResult")
                if any(item.get("outcome") != "Passed" for item in result):
                    raise RuntimeError("Every selected retention and workbook case must pass.")
                for case in ("Retention_preserves_held_report_pages", "Retention_Should_Remove_Expired_Rows",
                             "Workbook_blocks_rollback_together_and_expire_with_the_run"):
                    if not any(case in item.get("testName", "") and item.get("outcome") == "Passed" for item in result):
                        raise RuntimeError(f"Missing successful PostgreSQL case {case}")
                return
            if args.signals_only:
                drill = runpy.run_path(str(Path(__file__).with_name("security-signals-drill.py")))
                drill["exercise"](pg("psql"), env, Path(work))
                return
            if args.rls_only:
                database = "rls_attendance_pilot"
                for role in ("pilot_owner", "pilot_app", "pilot_worker"):
                    secret = secrets.token_hex(24)
                    subprocess.run(
                        [pg("psql"), "-Xq", "-v", "ON_ERROR_STOP=1", "-d", "postgres"],
                        cwd=root, env=env, check=True, text=True,
                        input=f"CREATE ROLE {role} LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{secret}';")
                    env[role.upper()] = secret
                run("createdb", "-O", "pilot_owner", database)
                env["ATTENDANCE_PILOT_PORT"] = port
                for key in ("PGPASSWORD", "PGUSER", "PROTECTION_RECOVERY_DRILL"):
                    del env[key]
                run("dotnet", "test", project, *output, "--no-build",
                    "--results-directory", work, "--logger", "trx;LogFileName=pilot.trx",
                    "--filter", "FullyQualifiedName~AttendanceRowSecurity_Tests")
                result = ET.parse(Path(work) / "pilot.trx").findall(".//{*}UnitTestResult")
                if len(result) != 1 or result[0].get("outcome") != "Passed":
                    raise RuntimeError("Attendance pilot must run and pass.")
                metrics = result[0].findtext("./{*}Output/{*}StdOut", "")
                samples = [line for line in metrics.splitlines() if line.startswith("Attendance pilot ")]
                if len(samples) != 2:
                    raise RuntimeError("Missing baseline or policy timings.")
                print(*samples, sep="\n")
                return

            fixtures = (
                ("STUDENT_PROTECTION_TEST_POSTGRES", "student_protection_tests_drill"),
                ("HR_PROTECTION_MIGRATION_TEST_POSTGRES", "payroll_tests_drill"),
                ("HR_STATUTORY_MIGRATION_TEST_POSTGRES", "payroll_tests_statutory_drill"),
            )
            for variable, database in fixtures:
                run("createdb", database)
                env[variable] = (f"Host=127.0.0.1;Port={port};Database={database};"
                                 f"Username=drill;Password={password}")
            run("dotnet", "test", project, *output, "--no-build",
                "--results-directory", work,
                "--logger", "trx;LogFileName=drill.trx",
                "--filter", "FullyQualifiedName~StudentProtectionMigration_Tests|"
                "FullyQualifiedName~EmployeeProtectionMigration_Tests|"
                "FullyQualifiedName~HrStatutoryProtectionMigration_Tests")
            check_migration_results(Path(work) / "drill.trx")
            for _, database in fixtures:
                name = database + "_restore"
                history = subprocess.check_output(
                    [pg("psql"), "-XAtq", "-d", name, "-v", "ON_ERROR_STOP=1",
                     "-f", "scripts/deployment/protection-history.sql"],
                    cwd=root, env=env, text=True).splitlines()
                if len(history) != 5 or len(set(history)) != 5 or not all(row.endswith("|recorded") for row in history):
                    raise RuntimeError(f"Unexpected protection history in {name}: {history}")
                print(f"{name}: five expected migration entries recorded")
        finally:
            run("pg_ctl", "-D", data, "-m", "fast", "-w", "stop")


if __name__ == "__main__":
    main()
