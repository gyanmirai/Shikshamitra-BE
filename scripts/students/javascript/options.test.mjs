import assert from 'node:assert/strict';
import test from 'node:test';
import { resolve } from 'node:path';
import { optionsFromArgs } from './options.mjs';

const env = {
    MIGRATION_CSV_PATH: 'student report.csv',
    MIGRATION_TENANT_ID: '11111111-1111-4111-8111-111111111111',
    MIGRATION_OPERATOR_ID: '22222222-2222-4222-8222-222222222222',
    PGDATABASE: 'school',
    MIGRATION_BATCH_SIZE: '50',
    MIGRATION_VERBOSE: 'true',
    MIGRATION_REPORT_DIR: 'reports',
    MIGRATION_MODE: 'preview',
    MIGRATION_ACCEPT_ISSUES: 'false',
};

test('all migration options can be supplied by the environment', () => {
    const result = optionsFromArgs([], env);
    assert.equal(result.file, resolve('student report.csv'));
    assert.equal(result.tenant, env.MIGRATION_TENANT_ID);
    assert.equal(result.operator, env.MIGRATION_OPERATOR_ID);
    assert.equal(result.database, 'school');
    assert.equal(result.batchSize, 50);
    assert.equal(result.reportDir, resolve('reports'));
    assert.equal(result.verbose, true);
    assert.equal(result.target, true);
    assert.equal(result.apply, false);
    assert.equal(result.acceptIssues, false);
});

test('profile and apply modes and explicit CLI overrides work', () => {
    assert.equal(
        optionsFromArgs([], { ...env, MIGRATION_MODE: 'profile' }).target,
        false,
    );
    assert.equal(
        optionsFromArgs([], {
            ...env,
            MIGRATION_MODE: 'apply',
            MIGRATION_ACCEPT_ISSUES: 'true',
        }).apply,
        true,
    );
    const preview = optionsFromArgs(['--mode', 'preview'], {
        ...env,
        MIGRATION_MODE: 'apply',
    });
    assert.equal(preview.apply, false);
    assert.equal(
        optionsFromArgs(['--apply', '--accept-issues'], env).acceptIssues,
        true,
    );
    assert.equal(
        optionsFromArgs(['--apply', '--accept-issues'], env).apply,
        true,
    );
});

test('invalid settings are rejected before connecting and direct CLI usage still works', () => {
    assert.throws(
        () => optionsFromArgs([], { ...env, MIGRATION_TENANT_ID: '' }),
        /MIGRATION_TENANT_ID/,
    );
    assert.throws(
        () => optionsFromArgs([], { ...env, MIGRATION_ACCEPT_ISSUES: 'yes' }),
        /true or false/,
    );
    assert.throws(
        () => optionsFromArgs([], { ...env, MIGRATION_BATCH_SIZE: '251' }),
        /between 1 and 250/,
    );
    assert.equal(optionsFromArgs(['report.csv'], {}).target, false);
    assert.equal(
        optionsFromArgs(
            [
                'report.csv',
                '--tenant',
                env.MIGRATION_TENANT_ID,
                '--operator',
                env.MIGRATION_OPERATOR_ID,
                '--database',
                'school',
            ],
            {},
        ).apply,
        false,
    );
});
