import { createHash } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { parse } from 'csv-parse/sync';

export const normalize = (value) =>
    value.toUpperCase().replace(/[^A-Z0-9]/g, '');
export const sourceKey = (row) => JSON.stringify([row.Organization, row.Code]);
export const placementKey = (row) =>
    JSON.stringify([
        row.Batch,
        row.Organization,
        row.ClassName,
        row.DivisionName,
    ]);
export const value = (row, field) => row[field] || null;
export const identifiers = [
    ['AdhaarNumber', 'AdharNo', 12],
    ['PENNumber', 'PennNo', 11],
    ['ApaarIdNumber', 'ApparId', 12],
];
const required = [
    'Organization',
    'Batch',
    'Code',
    'Number',
    'FirstName',
    'LastName',
    'DateOfBirth',
    'Gender',
    'ClassName',
    'DivisionName',
    'RollNo',
    'StatusName',
    'AdmissionDate',
    'LeftDate',
    'AdmissionCategory',
];

export function uuid5(namespace, name) {
    const bytes = createHash('sha1')
        .update(Buffer.from(namespace.replaceAll('-', ''), 'hex'))
        .update(name)
        .digest()
        .subarray(0, 16);
    bytes[6] = (bytes[6] & 15) | 80;
    bytes[8] = (bytes[8] & 63) | 128;
    return formatUuid(bytes);
}

export function formatUuid(bytes) {
    const hex = bytes.toString('hex');
    return [
        hex.slice(0, 8),
        hex.slice(8, 12),
        hex.slice(12, 16),
        hex.slice(16, 20),
        hex.slice(20),
    ].join('-');
}

export const studentId = (tenant, row) =>
    uuid5(tenant, `DDVS-legacy:${row.Organization}:${row.Code}`);
export const profileKey = (first, middle, last, dob) =>
    JSON.stringify(
        [first, middle, last]
            .map((part) =>
                (part ?? '').trim().replace(/\s+/g, ' ').toLocaleLowerCase(),
            )
            .concat(dob ?? ''),
    );

export function dateOf(raw) {
    if (!/^\d{2}-\d{2}-\d{4}$/.test(raw ?? '')) return null;
    const [day, month, year] = raw.split('-');
    const iso = `${year}-${month}-${day}`;
    const timestamp = new Date(`${iso}T00:00:00Z`);
    return Number.isNaN(timestamp.getTime()) ||
        timestamp.toISOString().slice(0, 10) !== iso
        ? null
        : iso;
}

export function normalizedClass(raw) {
    const label = normalize(raw).replace(/^(CLASS|STANDARD|STD|GRADE)/, '');
    return (
        { JRKG: 'LKG', JUNIORKG: 'LKG', SRKG: 'UKG', SENIORKG: 'UKG' }[label] ??
        label
            .replace(/SCIENCE$/, 'SCI')
            .replace(/COMMERCE$/, 'COM')
            .replace(/HUMANITIES$/, 'HUM')
    );
}

export function academicPath(row) {
    const org = normalize(row.Organization);
    const cbse = /^DDVSCBSE(?:PREPRIMARY)?$/.test(org);
    if (
        !cbse &&
        !/^DDVS(?:EM|GM)(?:PREPRIMARY|PRIMARY|UPPERPRIMARY|SECONDARY|HIGHERSECONDARY)$/.test(
            org,
        )
    )
        throw new Error('unknown_organization');
    const year = /^(20\d{2})-(20\d{2})$/.exec(row.Batch);
    if (!year || Number(year[2]) !== Number(year[1]) + 1)
        throw new Error('invalid_academic_year');
    const medium = org.startsWith('DDVSGM') ? 'Gujarati' : 'English';
    const label = normalizedClass(row.ClassName);
    let className, stage, age, order;
    if (['LKG', 'UKG', 'BALVATIKA'].includes(label)) {
        className = label === 'BALVATIKA' ? 'Balvatika' : label;
        stage = label === 'BALVATIKA' ? 'Primary' : 'Pre-Primary';
        age = label === 'LKG' ? 4 : 5;
        order = label === 'UKG' ? 1 : 0;
    } else {
        const match = /^(1[0-2]|[1-9])(SCI|COM|HUM)?$/.exec(label);
        if (!match || Number(match[1]) >= 11 !== Boolean(match[2]))
            throw new Error('unknown_class_or_stream');
        const grade = Number(match[1]);
        className = `Class ${grade}${match[2] ? ` - ${match[2]}` : ''}`;
        stage =
            grade <= 5
                ? 'Primary'
                : grade <= 8
                  ? 'Upper-Primary'
                  : grade <= 10
                    ? 'Secondary'
                    : 'Higher Secondary';
        age = grade + 5;
        order = grade * 10 + ['', 'SCI', 'COM', 'HUM'].indexOf(match[2] ?? '');
    }
    if (
        (!cbse && org.replace(/^DDVS(?:EM|GM)/, '') !== normalize(stage)) ||
        (cbse && org.endsWith('PREPRIMARY') !== (stage === 'Pre-Primary'))
    )
        throw new Error('organization_class_mismatch');
    if (!/^[A-Z]$/.test(row.DivisionName)) throw new Error('invalid_division');
    return {
        year: row.Batch,
        start: `${year[1]}-06-01`,
        end: `${year[2]}-05-31`,
        board: cbse ? 0 : 1,
        medium,
        stage,
        className,
        age,
        order,
        division: row.DivisionName,
    };
}

export function validIdentifier(raw, length) {
    return Boolean(
        raw &&
        raw !== '0' &&
        new RegExp(`^\\d{${length}}$`).test(raw) &&
        !/^0+$/.test(raw),
    );
}

export function phones(raw) {
    return [
        ...new Set(
            (raw ?? '')
                .split(',')
                .map((part) => part.trim().replace(/^\+91(?=\d{10}$)/, ''))
                .filter((part) => /^\d{10}$/.test(part) && !/^0+$/.test(part)),
        ),
    ];
}

export async function loadSource(path) {
    const raw = await readFile(path);
    const hash = createHash('sha256').update(raw).digest('hex');
    const [headers, ...records] = parse(raw, {
        bom: true,
        skip_empty_lines: true,
        relax_column_count: false,
    });
    if (
        !headers ||
        new Set(headers).size !== headers.length ||
        headers.some((header) => !header)
    )
        throw new Error('CSV headers are empty or duplicated');
    const missing = required.filter((field) => !headers.includes(field));
    if (missing.length)
        throw new Error(`Missing CSV columns: ${missing.join(', ')}`);
    if (!records.length) throw new Error('CSV has no student records');
    const entries = records.map((record, index) => ({
        record: index + 2,
        row: Object.fromEntries(
            headers.map((header, column) => [header, record[column].trim()]),
        ),
    }));
    return { headers, entries, hash };
}

export function profile(source) {
    const issues = [],
        groups = new Map(),
        placements = new Map(),
        codes = new Map();
    const counts = {
        years: {},
        organizations: {},
        statuses: {},
        populated: {},
    };
    const withheld = new Map(identifiers.map(([field]) => [field, new Set()]));
    const count = (obj, key) => {
        obj[key] = (obj[key] ?? 0) + 1;
    };
    const issue = (record, code, severity = 'warning', field = null) =>
        issues.push({ record, severity, code, field });
    const group = (kind, key, entry) => {
        const id = JSON.stringify([kind, key]);
        if (!groups.has(id)) groups.set(id, { kind, records: [] });
        groups.get(id).records.push(entry.record);
    };
    for (const entry of source.entries) {
        const { row, record } = entry;
        count(counts.years, row.Batch);
        count(counts.organizations, row.Organization);
        count(counts.statuses, row.StatusName);
        for (const [field, raw] of Object.entries(row))
            if (raw) count(counts.populated, field);
        for (const field of [
            'FirstName',
            'Organization',
            'Code',
            'Batch',
            'ClassName',
            'DivisionName',
        ])
            if (!row[field]) issue(record, 'missing_required', 'error', field);
        if (row.Code !== row.Number)
            issue(record, 'code_number_mismatch', 'error', 'Code');
        if (!dateOf(row.DateOfBirth))
            issue(record, 'invalid_birth_date', 'error', 'DateOfBirth');
        if (!dateOf(row.AdmissionDate))
            issue(
                record,
                'missing_or_invalid_admission_date',
                'warning',
                'AdmissionDate',
            );
        if (!['Active', 'Left'].includes(row.StatusName))
            issue(record, 'unknown_status', 'error', 'StatusName');
        if (row.StatusName === 'Left' && !dateOf(row.LeftDate))
            issue(record, 'missing_or_invalid_left_date', 'error', 'LeftDate');
        if (!['Male', 'Female', 'Other'].includes(row.Gender))
            issue(record, 'unknown_gender', 'error', 'Gender');
        if (!['General', 'RTE'].includes(row.AdmissionCategory))
            issue(record, 'unknown_category', 'error', 'AdmissionCategory');
        if (!/^\d+$/.test(row.RollNo) || Number(row.RollNo) > 2147483647)
            issue(record, 'invalid_roll', 'error', 'RollNo');
        else if (row.StatusName === 'Active' && Number(row.RollNo) === 0)
            issue(record, 'active_without_roll', 'warning', 'RollNo');
        if (
            row.CasteCategory &&
            !['GENERAL', 'OBC', 'SC', 'ST'].includes(row.CasteCategory)
        )
            issue(
                record,
                'unmapped_caste_category',
                'warning',
                'CasteCategory',
            );
        if (!phones(row.ParentContactNo).length)
            issue(
                record,
                'missing_or_invalid_parent_phone',
                'warning',
                'ParentContactNo',
            );
        for (const [field, , length] of identifiers) {
            if (validIdentifier(row[field], length))
                group(field, row[field], entry);
            else if (row[field] && row[field] !== '0') {
                withheld.get(field).add(record);
                issue(record, 'invalid_identifier_withheld', 'warning', field);
            }
        }
        for (const field of ['FatherAdhaarNumber', 'MotherAdhaarNumber'])
            if (
                row[field] &&
                row[field] !== '0' &&
                !validIdentifier(row[field], 12)
            )
                issue(
                    record,
                    'invalid_parent_identifier_withheld',
                    'warning',
                    field,
                );
        group('organization_code', sourceKey(row), entry);
        if (!codes.has(row.Code)) codes.set(row.Code, new Set());
        codes.get(row.Code).add(row.Organization);
        if (row.FirstName && dateOf(row.DateOfBirth))
            group(
                'potential_same_name_and_birth_date',
                profileKey(
                    row.FirstName,
                    row.MiddleName,
                    row.LastName,
                    dateOf(row.DateOfBirth),
                ),
                entry,
            );
        try {
            entry.path = academicPath(row);
            const key = JSON.stringify([
                entry.path.year,
                entry.path.board,
                entry.path.medium,
                entry.path.stage,
                entry.path.className,
                entry.path.division,
            ]);
            entry.canonicalPlacement = key;
            if (!placements.has(key))
                placements.set(key, {
                    ...entry.path,
                    count: 0,
                    active: 0,
                    sourceKeys: new Set(),
                });
            const placement = placements.get(key);
            placement.count++;
            placement.active += Number(row.StatusName === 'Active');
            placement.sourceKeys.add(placementKey(row));
            if (row.StatusName === 'Active' && Number(row.RollNo) > 0)
                group('active_roll', [key, Number(row.RollNo)], entry);
        } catch (error) {
            issue(record, error.message, 'error', 'ClassName');
        }
    }
    const duplicates = [];
    for (const { kind, records } of groups.values()) {
        if (records.length < 2) continue;
        duplicates.push({ kind, records });
        for (const record of records) {
            if (kind === 'potential_same_name_and_birth_date') {
                issue(
                    record,
                    'possible_duplicate_profile',
                    'warning',
                    'DateOfBirth',
                );
                continue;
            }
            const blocking = !withheld.has(kind);
            if (!blocking) withheld.get(kind).add(record);
            issue(
                record,
                blocking
                    ? 'duplicate_source_key_or_roll'
                    : 'duplicate_identifier_withheld',
                blocking ? 'error' : 'warning',
                kind,
            );
        }
    }
    const report = {
        sourceSha256: source.hash,
        students: source.entries.length,
        columns: source.headers.length,
        ...counts,
        crossOrganizationCodeGroups: [...codes.values()].filter(
            (organizations) => organizations.size > 1,
        ).length,
        placements: [...placements.values()].map((item) => ({
            ...item,
            sourceKeys: [...item.sourceKeys],
        })),
        duplicates,
        issues,
    };
    return { report, withheld, placements };
}
