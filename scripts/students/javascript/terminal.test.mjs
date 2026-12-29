import assert from 'node:assert/strict';
import test from 'node:test';
import { createTerminalReporter, formatTerminalError } from './terminal.mjs';

function capture(verbose = false) {
    const lines = [];
    const reporter = createTerminalReporter({
        verbose,
        color: false,
        columns: 80,
        write: (line) => lines.push(line),
    });
    return { reporter, output: () => lines.join('\n') };
}

test('CSV warnings are grouped by issue with sample record numbers', () => {
    const { reporter, output } = capture(true);
    const issues = Array.from({ length: 8 }, (_, index) => ({
        severity: 'warning',
        code: 'active_without_roll',
        record: index + 2,
    }));
    for (const issue of issues) reporter.event('source_issue', issue);
    reporter.sourceIssues(issues);
    assert.match(output(), /WARN\s+8\s+Active student has no roll number/);
    assert.match(output(), /CSV records 2, 3, 4, 5 \(\+4 more\)/);
    assert.equal(
        output().match(/Active student has no roll number/g).length,
        1,
    );
    assert.doesNotMatch(output(), /\{"|\x1b/);
});

test('progress distinguishes staged, skipped and failed rows and rollback results', () => {
    const { reporter, output } = capture();
    reporter.event('progress', {
        processed: 50,
        total: 100,
        created: 42,
        skipped: 7,
        failed: 1,
    });
    reporter.event('student_failed', {
        record: 6,
        error: { code: '23505', constraint: 'student_constraint' },
    });
    reporter.event('transaction_rolled_back', {
        created: 42,
        skipped: 7,
        failed: 1,
    });
    reporter.finish('failed', {
        elapsedSeconds: 4,
        created: 42,
        skipped: 7,
        failed: 1,
    });
    assert.match(output(), /50\.0%\s+50 \/ 100 processed/);
    assert.match(output(), /Staged 42\s+\|\s+Skipped 7\s+\|\s+Failed 1/);
    assert.match(
        output(),
        /Record 6 \| The database rejected a duplicate value/,
    );
    assert.match(output(), /ROLLED BACK/);
    assert.doesNotMatch(output(), /Migration committed/);
});

test('verbose student entries give class and status without student identity details', () => {
    const { reporter, output } = capture(true);
    reporter.event('student_staged', {
        record: 42,
        organization: 'DDVS EM PRIMARY',
        class: '5',
        division: 'A',
        sourceStatus: 'Active',
        id: 'internal-id',
    });
    reporter.finish('committed', {
        created: 1,
        skipped: 0,
        failed: 0,
        withheldRolls: 0,
        elapsedSeconds: 2,
    });
    assert.match(
        output(),
        /STAGED\s+Record 42 \| DDVS EM PRIMARY \| Class 5 \/ Division A \| Active/,
    );
    assert.match(output(), /Migration committed successfully/);
    assert.match(output(), /Students imported\s+1/);
    assert.doesNotMatch(output(), /internal-id/);
    assert.match(
        formatTerminalError({ code: 'unknown_or_inactive_target_tenant' }),
        /tenant could not be found/,
    );
});
