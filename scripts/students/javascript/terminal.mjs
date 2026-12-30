import { basename } from 'node:path';

const issueLabels = {
    active_without_roll: 'Active student has no roll number',
    invalid_parent_identifier_withheld: 'Invalid parent Aadhaar (withheld)',
    invalid_identifier_withheld: 'Invalid student identifier (withheld)',
    missing_or_invalid_parent_phone: 'Missing or invalid parent phone',
    unmapped_caste_category: 'Unsupported caste category',
    missing_or_invalid_admission_date: 'Missing or invalid admission date',
    duplicate_identifier_withheld: 'Duplicate student identifier (withheld)',
    possible_duplicate_profile: 'Possible duplicate name and birth date',
    duplicate_source_key_or_roll:
        'Duplicate student code or active roll number',
    missing_required: 'Required field is missing',
    code_number_mismatch: 'Student code and number disagree',
    invalid_birth_date: 'Invalid birth date',
    unknown_status: 'Unknown student status',
    missing_or_invalid_left_date: 'Missing or invalid leaving date',
    unknown_gender: 'Unknown gender',
    unknown_category: 'Unknown admission category',
    invalid_roll: 'Invalid roll number',
    unknown_organization: 'Unknown organization',
    invalid_academic_year: 'Invalid academic year',
    unknown_class_or_stream: 'Unknown class or stream',
    organization_class_mismatch: 'Organization and class do not match',
    invalid_division: 'Invalid division',
    roll_conflict_withheld: 'Roll number already in use (withheld)',
    existing_student_source_hash_changed:
        'Source has changed for an existing student',
};

const entityLabels = {
    academic_Years: 'Academic year',
    academic_EducationBoards: 'Education board',
    academic_EducationMediums: 'Medium',
    academic_EducationMediumStages: 'Academic stage',
    academic_Standards: 'Class',
    academic_Divisions: 'Division',
    AppStudentGrUniquenessPolicies: 'GR uniqueness policy',
    AppStudentOnboardingSettings: 'Onboarding settings',
    AppStudentIdentifierSeries: 'GR numbering series',
};

const errorLabels = {
    schema_missing_verified_migration_access:
        'The target needs the verified migration backend update and its database migration before importing students.',
    verified_migration_requires_tenant_admin:
        'Verified migrations require an active user with the built-in admin role in the selected tenant.',
    ENOENT: 'The CSV or a required file could not be found. Check its path in .env.',
    EACCES: 'The required file or directory is not accessible. Check its permissions.',
    ECONNREFUSED:
        'Could not connect to PostgreSQL. Check the host, port and server status.',
    ETIMEDOUT: 'The database connection timed out.',
    ENOTFOUND: 'The database host could not be found.',
    '28P01': 'PostgreSQL rejected the supplied username or password.',
    '3D000': 'The configured PostgreSQL database does not exist.',
    23505: 'The database rejected a duplicate value.',
    23503: 'A related database record could not be found.',
    23502: 'The database requires a value that is missing.',
    23514: 'A database validation constraint was violated.',
    42501: 'The database account does not have the required permissions.',
    22001: 'A field exceeds the database length limit.',
    40001: 'Another database transaction conflicted with this migration. Retry the run.',
    '40P01': 'The database detected a transaction deadlock. Retry the run.',
    '55P03':
        'A required database lock was unavailable. Retry when the database is quieter.',
    57014: 'A database operation exceeded its time limit.',
    source_blockers_require_correction:
        'Correct the blocking CSV issues before running the database migration.',
    review_preflight_and_pass_accept_issues:
        'Review the CSV warnings and set MIGRATION_ACCEPT_ISSUES=true before applying.',
    connected_database_name_mismatch:
        'The connected database does not match the configured target database.',
    unknown_or_inactive_target_tenant:
        'The target tenant could not be found or is inactive.',
    operator_is_not_active_target_tenant_user:
        'The operator must be an active user of the target tenant.',
    student_errors_require_correction:
        'Correct the failed student records before retrying the migration.',
    target_roll_conflicts_require_acknowledgement:
        'Review the roll number conflicts before applying the migration.',
    possible_existing_student_name_and_birth_date_match:
        'An existing student has the same name and birth date. Review the possible duplicate.',
    existing_student_identity_conflict:
        'The existing student does not match the migration identity.',
    existing_student_missing_year_enrollment:
        'The existing student is missing an enrollment for this academic year.',
    existing_student_incomplete_profile:
        'The existing student profile is incomplete.',
    schema_missing_current_gr_functions:
        'The current GR numbering database functions are missing. Check the backend migrations.',
};

const number = new Intl.NumberFormat('en-US');
const count = (value) => number.format(value ?? 0);
const humanize = (value) =>
    String(value ?? '')
        .replaceAll('_', ' ')
        .replace(/^[a-z]/, (first) => first.toUpperCase());
const clean = (value) =>
    String(value ?? '').replace(/[\u0000-\u001f\u007f-\u009f]/g, ' ');
const issueName = (code) => issueLabels[code] ?? humanize(code);

export function formatTerminalError(error = {}) {
    const code = String(error.code ?? 'unknown_error');
    let message = errorLabels[code];
    if (code.startsWith('existing_identity_conflict:'))
        message = `A matching ${code.split(':')[1]} already belongs to an existing student.`;
    if (code.startsWith('CSV_'))
        message = `The CSV could not be parsed (${code}). Check the file structure.`;
    message ??= code.includes(' ') ? code : humanize(code);
    const details = [
        error.table && `Table ${error.table}`,
        error.column && `Field ${error.column}`,
        error.constraint && `Constraint ${error.constraint}`,
    ].filter(Boolean);
    return clean([message, ...details].join(' | '));
}

export function createTerminalReporter({
    verbose = false,
    color = Boolean(
        process.stdout.isTTY && !Object.hasOwn(process.env, 'NO_COLOR'),
    ),
    columns = process.stdout.columns ?? 100,
    write = console.log,
} = {}) {
    const style = (text, code) =>
        color ? `\x1b[${code}m${text}\x1b[0m` : text;
    const heading = (text) => {
        write('');
        write(style(text, '1'));
    };
    const status = (label, code) => style(label.padEnd(8), code);
    const keyValue = (label, value) =>
        write(`  ${label.padEnd(24)} ${clean(value)}`);
    let studentsStarted = false;

    function beginStudents() {
        if (studentsStarted) return;
        heading('Student records');
        studentsStarted = true;
    }

    function sourceIssues(issues) {
        heading('Data quality');
        if (issues.length === 0) {
            write(`  ${style('PASS', '32')}  No data issues found.`);
            return;
        }
        const groups = new Map();
        for (const issue of issues) {
            const key = `${issue.severity}:${issue.code}`;
            if (!groups.has(key))
                groups.set(key, {
                    severity: issue.severity,
                    code: issue.code,
                    records: new Set(),
                    total: 0,
                });
            const group = groups.get(key);
            group.total++;
            group.records.add(issue.record);
        }
        const sorted = [...groups.values()].sort(
            (first, second) =>
                Number(second.severity === 'error') -
                    Number(first.severity === 'error') ||
                second.total - first.total,
        );
        write('  Severity  Count   Issue (a record may have multiple flags)');
        for (const group of sorted) {
            const records = [...group.records].sort((a, b) => a - b);
            const examples = records.slice(0, 4).join(', ');
            const remaining = records.length - Math.min(records.length, 4);
            const label =
                group.severity === 'error'
                    ? status('BLOCK', '31')
                    : status('WARN', '33');
            const affected =
                group.total !== records.length
                    ? ` (${count(records.length)} records)`
                    : '';
            write(
                `  ${label} ${count(group.total).padStart(5)}   ${issueName(group.code)}${affected}`,
            );
            write(
                `                   CSV records ${examples}${remaining ? ` (+${count(remaining)} more)` : ''}`,
            );
        }
        write('');
        write('  All affected records are listed in problems.csv.');
    }

    function results(data, label) {
        if (data.created === undefined) return;
        keyValue(label, count(data.created));
        if (data.migrationVerified !== undefined)
            keyValue(
                data.committed ? 'Migration verified' : 'Verification staged',
                count(data.migrationVerified),
            );
        keyValue('Already imported', count(data.skipped));
        if (data.skippedPendingReview > 0)
            keyValue(
                'Existing pending review',
                count(data.skippedPendingReview),
            );
        keyValue('Failed', count(data.failed));
        keyValue('Roll numbers withheld', count(data.withheldRolls));
    }

    function event(type, data) {
        switch (type) {
            case 'run_started':
                heading('ShikshaMitra | Student migration');
                keyValue(
                    'Mode',
                    {
                        profile: 'CSV review',
                        preview: 'Database preview (rollback)',
                        apply: 'Database import (commit)',
                    }[data.mode] ?? data.mode,
                );
                if (data.sourceFile)
                    keyValue('CSV file', basename(data.sourceFile));
                write('  Reading and validating CSV records...');
                break;
            case 'source_profiled':
                heading('CSV overview');
                keyValue('Student records', count(data.students));
                keyValue('Active students', count(data.statuses?.Active));
                keyValue('Left students', count(data.statuses?.Left));
                keyValue(
                    'Academic year',
                    Object.keys(data.years ?? {}).join(', '),
                );
                keyValue('Organizations', count(data.organizations));
                keyValue('Class/division groups', count(data.placements));
                keyValue('CSV columns', count(data.columns));
                write('');
                write(
                    `  ${style(`${count(data.blockers)} blocking issues`, data.blockers ? '31' : '32')}  |  ${style(`${count(data.warnings)} warnings`, data.warnings ? '33' : '32')}`,
                );
                break;
            case 'source_issue':
                break;
            case 'database_connecting':
                heading('Database verification');
                keyValue('Database', data.database);
                write('  Checking connection, tenant and schema...');
                break;
            case 'database_verified':
                write(
                    `  ${style('PASS', '32')}  Target database, tenant and operator verified.`,
                );
                heading('Academic setup');
                break;
            case 'entity_created':
            case 'entity_reused':
                if (type === 'entity_created' || verbose) {
                    const prefix =
                        type === 'entity_created'
                            ? status('CREATED', '32')
                            : status('REUSED', '36');
                    write(
                        `  ${prefix} ${entityLabels[data.table] ?? data.table}: ${clean(data.label)}`,
                    );
                }
                break;
            case 'gr_rule_created':
                write(
                    `  ${status('CREATED', '32')} GR rule: ${clean(data.label)}`,
                );
                break;
            case 'student_staged':
                beginStudents();
                if (verbose)
                    write(
                        `  ${status('STAGED', '36')} Record ${count(data.record)} | ${clean(data.organization)} | Class ${clean(data.class)} / Division ${clean(data.division)} | ${clean(data.sourceStatus)}`,
                    );
                break;
            case 'student_skipped':
                beginStudents();
                if (verbose)
                    write(
                        `  ${status('SKIPPED', '36')} Record ${count(data.record)} | Already imported${data.pendingReview ? ' (pending historical review)' : ''}`,
                    );
                break;
            case 'student_warning':
                beginStudents();
                write(
                    `  ${status('WARN', '33')} Record ${count(data.record)} | ${issueName(data.code)}`,
                );
                break;
            case 'student_failed':
                beginStudents();
                write(
                    `  ${status('FAILED', '31')} Record ${count(data.record)} | ${formatTerminalError(data.error)}`,
                );
                break;
            case 'progress': {
                beginStudents();
                const ratio = data.total
                    ? Math.min(1, data.processed / data.total)
                    : 1;
                const size = columns < 90 ? 14 : 24;
                const filled = Math.floor(size * ratio);
                const bar = `[${'='.repeat(filled)}${'.'.repeat(size - filled)}]`;
                write(
                    `  ${style(bar, '36')} ${(ratio * 100).toFixed(1).padStart(5)}%  ${count(data.processed)} / ${count(data.total)} processed`,
                );
                write(
                    `  Staged ${count(data.created)}  |  Skipped ${count(data.skipped)}  |  Failed ${count(data.failed)}`,
                );
                break;
            }
            case 'division_capacity_expanded':
                write(
                    `  ${status('UPDATED', '36')} Division capacity ${count(data.from)} to ${count(data.to)}`,
                );
                break;
            case 'transaction_rolled_back':
                write(
                    `  ${style('ROLLED BACK', '33')}  Staged database changes were discarded.`,
                );
                break;
            case 'transaction_outcome_unknown':
                write(
                    `  ${style('ERROR', '31')}  The transaction outcome could not be confirmed. Check the database before retrying.`,
                );
                break;
            case 'run_failed':
                write(
                    `  ${style('ERROR', '31')}  ${formatTerminalError(data.error)}`,
                );
                break;
        }
    }

    function finish(outcome, data) {
        heading('Result');
        switch (outcome) {
            case 'profile_complete':
                write(
                    `  ${style('COMPLETE', '32')}  CSV review finished. Select preview mode to rehearse the migration.`,
                );
                break;
            case 'profile_has_blockers':
                write(
                    `  ${style('BLOCKED', '31')}  Correct the blocking CSV issues before migration.`,
                );
                break;
            case 'preview_rolled_back':
                write(
                    `  ${style('COMPLETE', '32')}  Preview finished. All database writes were rolled back.`,
                );
                results(data, 'Students rehearsed');
                break;
            case 'committed':
                write(
                    `  ${style('COMPLETE', '32')}  Migration committed successfully.`,
                );
                results(data, 'Students imported');
                break;
            case 'failed':
                write(
                    `  ${style('STOPPED', '31')}  Review the error and reports before retrying.`,
                );
                results(data, 'Students staged');
                break;
        }
        keyValue('Elapsed time', `${count(data.elapsedSeconds)}s`);
    }

    function reports(directory, hasProfile) {
        heading('Reports');
        write(`  ${clean(directory)}`);
        if (hasProfile) write('  preflight.json   Detailed CSV analysis');
        write('  problems.csv     Affected CSV records');
        write('  events.ndjson    Full migration activity');
        write('  summary.json     Run result and counts');
        write('');
    }

    return { event, sourceIssues, finish, reports };
}
