import { parseArgs } from 'node:util';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

function readBoolean(raw, name, fallback = false) {
    if (raw === undefined || raw === '') return fallback;
    if (raw.toLowerCase() === 'true') return true;
    if (raw.toLowerCase() === 'false') return false;
    throw new Error(`${name} must be true or false.`);
}

export function optionsFromArgs(
    args = process.argv.slice(2),
    env = process.env,
) {
    const { values, positionals } = parseArgs({
        args,
        allowPositionals: true,
        options: {
            tenant: { type: 'string' },
            operator: { type: 'string' },
            database: { type: 'string' },
            mode: { type: 'string' },
            'report-dir': { type: 'string' },
            'batch-size': { type: 'string' },
            verbose: { type: 'boolean' },
            'accept-issues': { type: 'boolean' },
            apply: { type: 'boolean' },
            help: { type: 'boolean' },
        },
    });
    if (values.help) return { help: true };
    const csv = positionals[0] ?? env.MIGRATION_CSV_PATH;
    if (positionals.length > 1 || !csv)
        throw new Error(
            'Set MIGRATION_CSV_PATH or provide one CSV path. See --help.',
        );

    const tenant = (values.tenant ?? env.MIGRATION_TENANT_ID)?.toLowerCase();
    const operator = (
        values.operator ?? env.MIGRATION_OPERATOR_ID
    )?.toLowerCase();
    const database =
        values.database ?? (env.MIGRATION_DATABASE || env.PGDATABASE);
    if (values.apply && values.mode && values.mode !== 'apply')
        throw new Error('--apply conflicts with the selected --mode.');

    const cliTarget = Boolean(
        values.tenant || values.operator || values.database,
    );
    const mode = values.apply
        ? 'apply'
        : (values.mode ??
          (cliTarget
              ? 'preview'
              : env.MIGRATION_MODE ||
                (tenant || operator ? 'preview' : 'profile')));
    if (!['profile', 'preview', 'apply'].includes(mode))
        throw new Error('MIGRATION_MODE must be profile, preview or apply.');

    const target = mode !== 'profile';
    const uuid =
        /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
    if (
        target &&
        (!uuid.test(tenant ?? '') || !uuid.test(operator ?? '') || !database)
    )
        throw new Error(
            'Database runs require MIGRATION_TENANT_ID, MIGRATION_OPERATOR_ID and PGDATABASE (or MIGRATION_DATABASE).',
        );

    const batchSize = Number(
        values['batch-size'] ?? (env.MIGRATION_BATCH_SIZE || '100'),
    );
    if (!Number.isInteger(batchSize) || batchSize < 1 || batchSize > 250)
        throw new Error('Batch size must be an integer between 1 and 250.');

    return {
        file: resolve(csv),
        reportDir: resolve(
            values['report-dir'] ??
                (env.MIGRATION_REPORT_DIR ||
                    fileURLToPath(
                        new URL('./migration-reports/', import.meta.url),
                    )),
        ),
        tenant,
        operator,
        database,
        target,
        batchSize,
        apply: mode === 'apply',
        acceptIssues:
            values['accept-issues'] ??
            readBoolean(env.MIGRATION_ACCEPT_ISSUES, 'MIGRATION_ACCEPT_ISSUES'),
        verbose:
            values.verbose ??
            readBoolean(env.MIGRATION_VERBOSE, 'MIGRATION_VERBOSE'),
    };
}
