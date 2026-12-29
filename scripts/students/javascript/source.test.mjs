import assert from 'node:assert/strict';
import test from 'node:test';
import { academicPath, dateOf, profile, studentId, uuid5 } from './source.mjs';
import { buildRecords } from './records.mjs';

const tenant = '11111111-1111-4111-8111-111111111111';
const operator = '22222222-2222-4222-8222-222222222222';
const example = {
    Organization: 'DDVS EM PRIMARY',
    Batch: '2026-2027',
    Code: '101',
    Number: '101',
    FirstName: 'Sample',
    MiddleName: '',
    LastName: 'Student',
    DateOfBirth: '12-06-2016',
    Gender: 'Female',
    ClassName: '5',
    DivisionName: 'A',
    RollNo: '1',
    StatusName: 'Active',
    AdmissionDate: '01-06-2026',
    LeftDate: '',
    AdmissionCategory: 'General',
    ParentContactNo: '9999999999',
    PENNumber: '12345678901',
};

test('UUID v5 uses the standard namespace algorithm and organization-specific identity', () => {
    assert.equal(
        uuid5('6ba7b810-9dad-11d1-80b4-00c04fd430c8', 'www.widgets.com'),
        '21f7f8de-8051-5b89-8680-0195ef798b6a',
    );
    assert.equal(
        studentId(tenant, example),
        studentId(tenant, { ...example, ClassName: '4' }),
    );
    assert.notEqual(
        studentId(tenant, example),
        studentId(tenant, { ...example, Organization: 'DDVS - GM - PRIMARY' }),
    );
});

test('academic hierarchy resolves grade, year, medium and aliases', () => {
    assert.deepEqual(academicPath(example), {
        year: '2026-2027',
        start: '2026-06-01',
        end: '2027-05-31',
        board: 1,
        medium: 'English',
        stage: 'Primary',
        className: 'Class 5',
        age: 10,
        order: 50,
        division: 'A',
    });
    assert.equal(
        academicPath({
            ...example,
            Organization: 'DDVS - GM - PRE-PRIMARY',
            ClassName: 'JR.K.G',
        }).className,
        'LKG',
    );
    assert.throws(
        () =>
            academicPath({
                ...example,
                Organization: 'DDVS - EM - UPPER-PRIMARY',
            }),
        /organization_class_mismatch/,
    );
    assert.equal(dateOf('29-02-2024'), '2024-02-29');
    assert.equal(dateOf('29-02-2023'), null);
});

test('source identity duplicates and duplicate active roll are blockers; repeated PEN is withheld', () => {
    const entries = [
        { record: 2, row: example },
        { record: 3, row: { ...example, Code: '102', Number: '102' } },
    ];
    const result = profile({
        headers: Object.keys(example),
        entries,
        hash: 'test',
    });
    assert.equal(
        result.report.issues.filter(
            (item) => item.code === 'duplicate_source_key_or_roll',
        ).length,
        2,
    );
    assert.deepEqual([...result.withheld.get('PENNumber')], [2, 3]);
    assert.equal(result.placements.size, 1);
});

test('historical exit is inactive and records depend on the actual academic IDs', () => {
    const row = {
        ...example,
        StatusName: 'Left',
        LeftDate: '01-08-2026',
        AdmissionDate: '01-06-2020',
        AdmissionCategory: 'RTE',
    };
    const entry = { record: 2, row, path: academicPath(row) };
    const placement = Object.fromEntries(
        ['year', 'board', 'medium', 'stage', 'standard', 'division'].map(
            (field) => [field, { Id: uuid5(tenant, field) }],
        ),
    );
    const plan = buildRecords({
        tenant,
        operator,
        sourceHash: 'a'.repeat(64),
        entry,
        placement,
        gr: 'GSEB-000001',
        roll: 1,
        withheld: new Map([
            ['AdhaarNumber', new Set()],
            ['PENNumber', new Set()],
            ['ApaarIdNumber', new Set()],
        ]),
        targetIdentifiers: new Map([
            ['AdharNo', new Set()],
            ['PennNo', new Set()],
            ['ApparId', new Set()],
            ['AadhaarHash', new Set()],
        ]),
    });
    assert.equal(plan.records.get('AppStudents').Status, 8);
    const enrollment = plan.records.get('AppStudentEnrollments');
    assert.equal(enrollment.IsActive, false);
    assert.equal(enrollment.AcademicYearId, placement.year.Id);
    assert.equal(enrollment.DivisionId, placement.division.Id);
    assert.equal(enrollment.AdmissionEffectiveDate, null);
    assert.equal(
        plan.records.get('AppStudentIdentityCompliances').RteStatus,
        true,
    );
    assert.equal(
        plan.records.get('AppStudentRecordLegacyOverrides').Status,
        'MigrationVerified',
    );
    const verification = plan.records.get('AppStudentRecordLegacyOverrides');
    assert.equal(verification.DecidedByUserId, operator);
    assert.equal(verification.RequestedByUserId, operator);
    assert.ok(verification.DecidedAt);
    assert.equal(
        verification.EvidenceReference,
        `DDVS CSV SHA256 ${'a'.repeat(64)}; record 2`,
    );
});
