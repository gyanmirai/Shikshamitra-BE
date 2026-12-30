import {
    mkdirSync,
    openSync,
    closeSync,
    writeSync,
    writeFileSync,
} from 'node:fs';
import { basename, join } from 'node:path';
import { randomUUID } from 'node:crypto';
import { loadSource, profile } from './source.mjs';
import { columnCoverage } from './records.mjs';
import { migrate, safeError } from './database.mjs';
import { optionsFromArgs } from './options.mjs';
import { createTerminalReporter, formatTerminalError } from './terminal.mjs';

const help = `ShikshaMitra JavaScript student migration

  npm start
  node --env-file=.env migrate.mjs --mode preview
  node --env-file=.env migrate.mjs --mode apply --accept-issues
  node migrate.mjs <csv> [--report-dir <directory>]
  node migrate.mjs <csv> --tenant <uuid> --operator <uuid> --database <name>
  node migrate.mjs <csv> --tenant <uuid> --operator <uuid> --database <name> --apply --accept-issues

All migration settings can be supplied in .env. MIGRATION_MODE=profile reviews
the CSV, preview rehearses the transaction and rolls it back, and apply commits
only after the entire import succeeds. CLI options override file settings.

Options
  --mode <mode>             profile, preview or apply
  --report-dir <directory>  Parent directory for unique run reports
  --batch-size <number>     Student write batch size, 1–250 (default 100)
  --verbose                 Print individual student events in the terminal
  --accept-issues           Acknowledge source warnings and withheld roll conflicts
  --apply                   Commit the database transaction
  --help                    Show help
`;

async function main() {
    const options = optionsFromArgs();
    if (options.help) {
        console.log(help);
        return;
    }
    const mode = options.target
        ? options.apply
            ? 'apply'
            : 'preview'
        : 'profile';
    const directory = join(
        options.reportDir,
        `${new Date().toISOString().replaceAll(':', '-')}-${mode}-${randomUUID().slice(0, 8)}`,
    );
    mkdirSync(directory, { recursive: true, mode: 0o700 });
    const eventFile = openSync(join(directory, 'events.ndjson'), 'wx', 0o600);
    const problemFile = openSync(join(directory, 'problems.csv'), 'wx', 0o600);
    writeSync(problemFile, 'csv_record,severity,code,field,table,constraint\n');
    const started = Date.now();
    const terminal = createTerminalReporter({ verbose: options.verbose });
    let report;
    let progress = {};
    const createdEntities = {};
    const csvCell = (value) => `"${String(value ?? '').replaceAll('"', '""')}"`;
    const event = (type, data = {}) => {
        const item = { time: new Date().toISOString(), type, ...data };
        writeSync(eventFile, `${JSON.stringify(item)}\n`);
        if (
            ['source_issue', 'student_warning', 'student_failed'].includes(type)
        )
            writeSync(
                problemFile,
                [
                    data.record,
                    data.severity ??
                        (type === 'student_failed' ? 'error' : 'warning'),
                    data.code ?? data.error?.code,
                    data.field ?? data.error?.column,
                    data.error?.table,
                    data.error?.constraint,
                ]
                    .map(csvCell)
                    .join(',') + '\n',
            );
        if (type === 'progress') progress = { ...data };
        if (type === 'entity_created')
            createdEntities[data.table] =
                (createdEntities[data.table] ?? 0) + 1;
        terminal.event(type, data);
    };
    const finish = (outcome, extra = {}) => {
        const summary = {
            mode,
            outcome,
            elapsedSeconds: Math.round((Date.now() - started) / 1000),
            sourceSha256: report?.sourceSha256 ?? null,
            ...progress,
            createdEntities,
            ...extra,
        };
        writeFileSync(
            join(directory, 'summary.json'),
            JSON.stringify(summary, null, 2),
            { mode: 0o600 },
        );
        terminal.finish(outcome, summary);
    };
    try {
        event('run_started', {
            mode,
            reportDirectory: directory,
            sourceFile: basename(options.file),
        });
        const source = await loadSource(options.file);
        const analysis = profile(source);
        report = analysis.report;
        report.columnCoverage = columnCoverage(
            source.headers,
            report.populated,
        );
        const issueCounts = {};
        for (const item of report.issues)
            issueCounts[item.code] = (issueCounts[item.code] ?? 0) + 1;
        report.issueCounts = issueCounts;
        writeFileSync(
            join(directory, 'preflight.json'),
            JSON.stringify(report, null, 2),
            { mode: 0o600 },
        );
        const blockers = report.issues.filter(
            (item) => item.severity === 'error',
        ).length;
        const warnings = report.issues.length - blockers;
        event('source_profiled', {
            students: report.students,
            columns: report.columns,
            years: report.years,
            organizations: Object.keys(report.organizations).length,
            statuses: report.statuses,
            placements: report.placements.length,
            blockers,
            warnings,
            issueCounts,
        });
        for (const item of report.issues) event('source_issue', item);
        terminal.sourceIssues(report.issues);
        if (!options.target) {
            finish(blockers ? 'profile_has_blockers' : 'profile_complete', {
                blockers,
                warnings,
            });
            if (blockers) process.exitCode = 2;
            return;
        }
        if (blockers) throw new Error('source_blockers_require_correction');
        if (options.apply && warnings && !options.acceptIssues)
            throw new Error('review_preflight_and_pass_accept_issues');
        event('database_connecting', { database: options.database });
        const results = await migrate({ source, analysis, options, event });
        finish(options.apply ? 'committed' : 'preview_rolled_back', {
            ...results,
            blockers,
            warnings,
        });
    } catch (error) {
        const problem = safeError(error);
        event('run_failed', { error: problem });
        finish('failed', { error: problem });
        process.exitCode = 1;
    } finally {
        closeSync(eventFile);
        closeSync(problemFile);
        terminal.reports(directory, Boolean(report));
    }
}

main().catch((error) => {
    console.error(`Error: ${formatTerminalError(safeError(error))}`);
    process.exitCode = 1;
});
