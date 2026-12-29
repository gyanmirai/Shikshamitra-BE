import { createHash } from 'node:crypto';
import pg from 'pg';
import { audit, buildRecords, stamp, tableOrder } from './records.mjs';
import {
    dateOf,
    formatUuid,
    normalize,
    normalizedClass,
    profileKey,
    studentId,
    uuid5,
} from './source.mjs';

const setupTables = [
    'academic_Years',
    'academic_EducationBoards',
    'academic_EducationMediums',
    'academic_EducationMediumStages',
    'academic_Standards',
    'academic_Divisions',
    'AppStudentGrUniquenessPolicies',
    'AppStudentOnboardingSettings',
    'AppStudentIdentifierSeries',
];
const quote = (identifier) => `"${identifier.replaceAll('"', '""')}"`;
const rows = async (db, sql, args = []) => (await db.query(sql, args)).rows;
const one = async (db, sql, args = []) => (await rows(db, sql, args))[0];
const unique = (list) => {
    if (list.length > 1)
        throw new Error(
            'ambiguous_existing_academic_or_numbering_configuration',
        );
    return list[0];
};
const day = (raw) =>
    typeof raw === 'string' ? raw.slice(0, 10) : raw.toISOString().slice(0, 10);
const parseJson = (raw) => (typeof raw === 'string' ? JSON.parse(raw) : raw);
pg.types.setTypeParser(1114, (raw) => raw);
pg.types.setTypeParser(1082, (raw) => raw);

export function safeError(error) {
    if (/^[0-9A-Z]{5}$/.test(error.code ?? ''))
        return {
            code: error.code,
            table: error.table ?? null,
            constraint: error.constraint ?? null,
            column: error.column ?? null,
        };
    if (error.code) return { code: String(error.code) };
    if (error instanceof SyntaxError) return { code: 'invalid_json_or_syntax' };
    return { code: error.message };
}

async function insert(db, table, records) {
    if (!records.length) return;
    const groups = new Map();
    for (const row of records) {
        const columns = Object.keys(row).sort();
        const key = JSON.stringify(columns);
        if (!groups.has(key)) groups.set(key, { columns, records: [] });
        groups.get(key).records.push(row);
    }
    for (const { columns, records: group } of groups.values()) {
        const max = Math.floor(60000 / columns.length);
        for (let offset = 0; offset < group.length; offset += max) {
            const values = [],
                tuples = [];
            for (const row of group.slice(offset, offset + max))
                tuples.push(
                    `(${columns
                        .map((column) => {
                            values.push(row[column]);
                            return `$${values.length}`;
                        })
                        .join(',')})`,
                );
            await db.query(
                `INSERT INTO ${quote(table)} (${columns.map(quote).join(',')}) VALUES ${tuples.join(',')}`,
                values,
            );
        }
    }
}

async function update(db, table, tenant, id, values) {
    const columns = Object.keys(values);
    await db.query(
        `UPDATE ${quote(table)} SET ${columns.map((column, index) => `${quote(column)}=$${index + 1}`).join(',')} WHERE "TenantId"=$${columns.length + 1} AND "Id"=$${columns.length + 2}`,
        [...Object.values(values), tenant, id],
    );
}

const modified = (operator) => ({
    LastModificationTime: new Date().toISOString(),
    LastModifierId: operator,
    ConcurrencyStamp: stamp(),
});

async function verifySchema(db) {
    const expected = [
        ...setupTables,
        ...tableOrder,
        'AbpTenants',
        'AbpUsers',
        'AbpUserRoles',
        'AbpRoles',
        'AppStudentIdentifierAllocations',
        'AppStudentOnboardingCases',
        'academic_Rooms',
    ];
    const found = await rows(
        db,
        'SELECT table_name FROM information_schema.tables WHERE table_schema=current_schema() AND table_name=ANY($1::text[])',
        [expected],
    );
    const missing = expected.filter(
        (table) => !found.some((item) => item.table_name === table),
    );
    if (missing.length)
        throw new Error(`schema_missing_tables:${missing.join(',')}`);
    const functions = await one(
        db,
        "SELECT to_regprocedure('app_student_gr_lock(uuid)') IS NOT NULL AS lock, to_regprocedure('app_student_gr_assert_available(uuid,uuid,uuid,uuid,text,text)') IS NOT NULL AS availability, to_regprocedure('app_student_gr_board_key(integer,text)') IS NOT NULL AS board",
    );
    if (!functions.lock || !functions.availability || !functions.board)
        throw new Error('schema_missing_current_gr_functions');
    const verification = await one(
        db,
        `SELECT to_regclass('"IX_AppStudentRecordLegacyOverrides_MigrationVerified"') IS NOT NULL AS available`,
    );
    if (!verification.available)
        throw new Error('schema_missing_verified_migration_access');
}

async function ensureSetup(db, tenant, operator, sourcePlacements, event) {
    const result = new Map(),
        cached = new Map();
    const data = new Map();
    for (const table of setupTables.slice(0, 6))
        data.set(
            table,
            await rows(
                db,
                `SELECT * FROM ${quote(table)} WHERE "TenantId"=$1 AND NOT "IsDeleted"`,
                [tenant],
            ),
        );
    async function ensure(table, key, match, fields, namespace, idName, label) {
        if (cached.has(key)) return cached.get(key);
        const candidates = data.get(table);
        let entity = unique(candidates.filter(match));
        if (!entity) {
            entity = {
                ...audit(tenant, operator, uuid5(namespace, idName)),
                ...fields(candidates),
            };
            await insert(db, table, [entity]);
            candidates.push(entity);
            event('entity_created', { table, label, id: entity.Id });
        } else event('entity_reused', { table, label, id: entity.Id });
        cached.set(key, entity);
        return entity;
    }
    const sort = [
        'Pre-Primary',
        'Primary',
        'Upper-Primary',
        'Secondary',
        'Higher Secondary',
    ];
    const entries = [...sourcePlacements.entries()].sort(
        ([, a], [, b]) =>
            a.year.localeCompare(b.year) ||
            a.board - b.board ||
            a.medium.localeCompare(b.medium) ||
            sort.indexOf(a.stage) - sort.indexOf(b.stage) ||
            a.order - b.order ||
            a.division.localeCompare(b.division),
    );
    for (const [key, path] of entries) {
        const year = await ensure(
            'academic_Years',
            `year:${path.year}`,
            (item) =>
                normalize(item.Name) === normalize(path.year) ||
                normalize(item.Name) ===
                    `${path.year.slice(0, 4)}${path.year.slice(-2)}` ||
                (day(item.StartDate).slice(0, 4) === path.year.slice(0, 4) &&
                    day(item.EndDate).slice(0, 4) === path.year.slice(-4)),
            () => ({
                Name: path.year,
                StartDate: path.start,
                EndDate: path.end,
            }),
            tenant,
            `DDVS:year:${path.year}`,
            path.year,
        );
        if (
            day(year.StartDate).slice(0, 4) !== path.year.slice(0, 4) ||
            day(year.EndDate).slice(0, 4) !== path.year.slice(-4)
        )
            throw new Error('inconsistent_existing_academic_year');
        const board = await ensure(
            'academic_EducationBoards',
            `board:${year.Id}:${path.board}`,
            (item) =>
                item.AcademicYearId === year.Id && item.Type === path.board,
            () => ({
                AcademicYearId: year.Id,
                Type: path.board,
                StartDate: year.StartDate,
                EndDate: year.EndDate,
            }),
            year.Id,
            `DDVS:board:${path.board}`,
            path.board === 0 ? 'CBSE' : 'GSEB',
        );
        async function named(
            table,
            parent,
            parentField,
            name,
            fields,
            normalizer = normalize,
        ) {
            return ensure(
                table,
                `${table}:${parent.Id}:${normalizer(name)}`,
                (item) =>
                    item[parentField] === parent.Id &&
                    normalizer(item.Name) === normalizer(name),
                (candidates) => ({
                    [parentField]: parent.Id,
                    Name: name,
                    ...fields,
                    ...(Object.hasOwn(fields, 'SortOrder')
                        ? {
                              SortOrder:
                                  Math.max(
                                      -1,
                                      ...candidates
                                          .filter(
                                              (item) =>
                                                  item[parentField] ===
                                                  parent.Id,
                                          )
                                          .map((item) => item.SortOrder),
                                  ) + 1,
                          }
                        : {}),
                }),
                parent.Id,
                `DDVS:${table}:${normalizer(name).toLowerCase()}`,
                name,
            );
        }
        const medium = await named(
            'academic_EducationMediums',
            board,
            'EducationBoardId',
            path.medium,
            {},
        );
        const stage = await named(
            'academic_EducationMediumStages',
            medium,
            'EducationMediumId',
            path.stage,
            { SortOrder: 0 },
            (name) =>
                normalize(
                    name.replace(
                        /^(CBSE|GSEB)\s*-\s*(English|Gujarati)\s*-\s*/i,
                        '',
                    ),
                ),
        );
        const standard = await named(
            'academic_Standards',
            stage,
            'EducationMediumStageId',
            path.className,
            { AgeLowerLimit: path.age, SortOrder: 0 },
            normalizedClass,
        );
        const division = await named(
            'academic_Divisions',
            standard,
            'StandardId',
            path.division,
            {
                Strength: Math.max(1, path.active),
                RoomNumber: '',
                LeadershipRevision: 0,
                SortOrder: 0,
            },
            (name) => normalize(name).replace(/^DIVISION/, ''),
        );
        result.set(key, {
            year,
            board,
            medium,
            stage,
            standard,
            division,
            path,
            yearStart: day(year.StartDate),
            yearEnd: day(year.EndDate),
        });
    }
    return result;
}

const levels = [
    ['boardMode', 'boardIds', 'board', 16],
    ['mediumMode', 'academicMediumIds', 'medium', 8],
    ['stageMode', 'academicMediumStageIds', 'stage', 4],
    ['classMode', 'standardIds', 'standard', 2],
    ['divisionMode', 'divisionIds', 'division', 1],
];
const published = (rule) =>
    (rule.status ?? (rule.isActive !== false ? 'published' : 'superseded')) ===
    'published';
function resolveRule(rules, placement) {
    const today = new Date().toISOString().slice(0, 10);
    const matches = rules
        .filter(
            (rule) =>
                published(rule) &&
                (!rule.effectiveFrom || rule.effectiveFrom <= today) &&
                rule.campusMode !== 'selected' &&
                levels.every(
                    ([mode, ids, field]) =>
                        rule[mode] === 'all' ||
                        rule[ids]?.includes(placement[field].Id),
                ),
        )
        .map((rule) => ({
            rule,
            score: levels.reduce(
                (score, [mode, , , weight]) =>
                    score + (rule[mode] === 'selected' ? weight : 0),
                0,
            ),
        }))
        .sort((a, b) => b.score - a.score);
    if (matches.length > 1 && matches[0].score === matches[1].score)
        throw new Error('ambiguous_published_gr_rules');
    return matches[0]?.rule;
}

function seriesId(tenant, year, rule, rules) {
    let root = rule.id,
        predecessor = rule.previousVersionId;
    const visited = new Set([root]);
    while (predecessor) {
        if (visited.has(predecessor)) throw new Error('cyclic_gr_rule_history');
        visited.add(predecessor);
        root = predecessor;
        predecessor = rules.find((item) => item.id === root)?.previousVersionId;
    }
    const scope =
        rule.sequenceScope === 'academic-year' ||
        rule.resetPolicy === 'academic-year'
            ? year.replaceAll('-', '')
            : 'school';
    const bytes = createHash('sha256')
        .update(`${tenant}:onboarding-gr:${root}:${scope}`)
        .digest()
        .subarray(0, 16);
    bytes.subarray(0, 4).reverse();
    bytes.subarray(4, 6).reverse();
    bytes.subarray(6, 8).reverse();
    return formatUuid(bytes);
}

function defaultSettings() {
    return {
        readinessAccess: {
            requireDocuments: true,
            requireIdentifiers: true,
            requireApproval: true,
            blockActivation: true,
            studentAccount: false,
            guardianAccount: false,
            studentAccountAccess: 'optional',
            guardianAccountAccess: 'optional',
            verifiedGuardianContact: true,
            deliveryTiming: 'after-activation',
            sendStudentCredentialEmail: false,
            sendGuardianCredentialEmail: false,
            credentialSendingTime: 'activation',
            credentialProvisioningMode: 'manual',
            guardianAccountRelationship: 'guardian',
            approvalMode: 'always',
            approvalTriggers: ['manual-identifier', 'division-change'],
            checks: [
                ['admission', 'Admission approved', true, 'Admission team'],
                [
                    'placement',
                    'Class and Division',
                    true,
                    'Academic coordinator',
                ],
                [
                    'identifier',
                    'GR and Roll numbers',
                    true,
                    'Student administrator',
                ],
                ['documents', 'Required documents', true, 'Records team'],
                [
                    'accounts',
                    'Student and guardian access',
                    false,
                    'IT administrator',
                ],
            ].map(([key, label, blocking, owner]) => ({
                key,
                label,
                required: true,
                blocking,
                owner,
            })),
        },
        onboardingProfiles: [],
        grNumber: { assignmentMode: 'both', configurations: [] },
        rollNumber: { assignmentMode: 'both', configurations: [] },
        divisionChange: { configurations: [] },
    };
}

async function ensureNumbering(db, tenant, operator, placements, event) {
    const policies = new Map(),
        series = new Map(),
        years = new Map();
    const settingsRows = await rows(
        db,
        'SELECT * FROM "AppStudentOnboardingSettings" WHERE "TenantId"=$1 AND NOT "IsDeleted"',
        [tenant],
    );
    for (const placement of placements.values()) {
        const year = placement.year;
        if (!years.has(year.Id)) {
            const yearSetting = unique(
                settingsRows.filter((item) => item.AcademicYearId === year.Id),
            );
            const schoolSetting = unique(
                settingsRows.filter((item) => item.AcademicYearId === null),
            );
            const setting = yearSetting ?? schoolSetting;
            const configuration = setting
                ? parseJson(setting.ConfigurationJson)
                : defaultSettings();
            if (!Array.isArray(configuration.grNumber?.configurations))
                throw new Error('invalid_existing_gr_configuration');
            years.set(year.Id, {
                year,
                setting: yearSetting,
                configuration,
                changed: false,
                rules: configuration.grNumber.configurations,
            });
        }
        const state = years.get(year.Id),
            board = placement.board;
        if (!policies.has(board.Id)) {
            const { key } = await one(
                db,
                'SELECT app_student_gr_board_key("Type","ExtraProperties") AS key FROM "academic_EducationBoards" WHERE "TenantId"=$1 AND "Id"=$2',
                [tenant, board.Id],
            );
            let policy = await one(
                db,
                'SELECT * FROM "AppStudentGrUniquenessPolicies" WHERE "TenantId"=$1 AND "BoardKey"=$2',
                [tenant, key],
            );
            if (!policy) {
                const scopes = new Set(
                    state.rules
                        .filter(
                            (rule) =>
                                published(rule) &&
                                rule.boardIds?.includes(board.Id) &&
                                rule.grUniquenessScope,
                        )
                        .map((rule) => rule.grUniquenessScope),
                );
                if (scopes.size > 1)
                    throw new Error('existing_gr_scope_conflict');
                policy = {
                    Id: uuid5(tenant, `DDVS:gr-policy:${key}`),
                    TenantId: tenant,
                    BoardKey: key,
                    IsBoardWide: !scopes.has('section'),
                    ExtraProperties: '{}',
                    ConcurrencyStamp: stamp(),
                };
                await insert(db, 'AppStudentGrUniquenessPolicies', [policy]);
                const historical = await rows(
                    db,
                    `SELECT s."Id",s."AcademicBoardId",s."AcademicMediumStageId",s."GrNumber",s."GrNo" FROM "AppStudents" s JOIN "academic_EducationBoards" b ON b."Id"=s."AcademicBoardId" AND b."TenantId"=s."TenantId" WHERE s."TenantId"=$1 AND app_student_gr_board_key(b."Type",b."ExtraProperties")=$2 AND (s."GrNumber" IS NOT NULL OR s."GrNo" IS NOT NULL)`,
                    [tenant, key],
                );
                for (const student of historical)
                    for (const number of new Set(
                        [student.GrNumber, student.GrNo?.toString()].filter(
                            Boolean,
                        ),
                    ))
                        await db.query(
                            'SELECT app_student_gr_assert_available($1,$2,$3,$4,$5)',
                            [
                                tenant,
                                student.Id,
                                student.AcademicBoardId,
                                student.AcademicMediumStageId,
                                number,
                            ],
                        );
                const reserved = await rows(
                    db,
                    `SELECT a."StudentId",a."Value",b."Id" AS board_id,COALESCE(s."AcademicMediumStageId",c."IntendedStageId") AS stage_id FROM "AppStudentIdentifierAllocations" a LEFT JOIN "AppStudents" s ON s."Id"=a."StudentId" AND s."TenantId"=a."TenantId" LEFT JOIN "AppStudentOnboardingCases" c ON c."Id"=a."OnboardingCaseId" AND c."TenantId"=a."TenantId" JOIN "academic_EducationBoards" b ON b."Id"=COALESCE(s."AcademicBoardId",c."IntendedBoardId") AND b."TenantId"=a."TenantId" WHERE a."TenantId"=$1 AND a."IdentifierType"=0 AND app_student_gr_board_key(b."Type",b."ExtraProperties")=$2`,
                    [tenant, key],
                );
                for (const allocation of reserved)
                    await db.query(
                        'SELECT app_student_gr_assert_available($1,$2,$3,$4,$5)',
                        [
                            tenant,
                            allocation.StudentId,
                            allocation.board_id,
                            allocation.stage_id,
                            allocation.Value,
                        ],
                    );
                event('entity_created', {
                    table: 'AppStudentGrUniquenessPolicies',
                    id: policy.Id,
                    label: key,
                });
            }
            policies.set(board.Id, policy);
        }
        const policy = policies.get(board.Id);
        placement.policy = policy;
        let rule = resolveRule(state.rules, placement);
        if (!rule) {
            const boardName = board.Type === 0 ? 'CBSE' : 'GSEB';
            const section = policy.IsBoardWide
                ? ''
                : `-${normalize(placement.stage.Name)}`;
            const id = uuid5(
                board.Id,
                policy.IsBoardWide
                    ? 'DDVS:gr-rule:board'
                    : `DDVS:gr-rule:${placement.stage.Id}`,
            );
            if (state.rules.some((item) => item.id === id))
                throw new Error('inactive_or_future_gr_rule_requires_review');
            if (placement.path.start > new Date().toISOString().slice(0, 10))
                throw new Error(
                    'academic_year_is_not_yet_effective_for_gr_numbering',
                );
            rule = {
                id,
                name: `${boardName}${section} GR numbering`,
                status: 'published',
                isActive: true,
                grUniquenessScope: policy.IsBoardWide ? 'board' : 'section',
                boardMode: 'selected',
                boardIds: [board.Id],
                mediumMode: 'all',
                academicMediumIds: [],
                stageMode: policy.IsBoardWide ? 'all' : 'selected',
                academicMediumStageIds: policy.IsBoardWide
                    ? []
                    : [placement.stage.Id],
                classMode: 'all',
                standardIds: [],
                divisionMode: 'all',
                divisionIds: [],
                campusMode: 'all',
                campusIds: [],
                prefix: `${boardName}${section}-`,
                suffix: '',
                formatPattern: '{PREFIX}{SEQUENCE}{SUFFIX}',
                padding: 6,
                startingNumber: 1,
                maximumNumber: null,
                sequenceScope: 'school',
                resetPolicy: 'continuous',
                effectiveFrom: placement.path.start,
                manualEntryAllowed: true,
                requireManualApproval: true,
                requireManualReason: true,
                applicableProfileIds: [],
                version: 1,
            };
            state.rules.push(rule);
            state.changed = true;
            event('gr_rule_created', { id, label: rule.name });
        }
        if (
            rule.grUniquenessScope &&
            (rule.grUniquenessScope === 'board') !== policy.IsBoardWide
        )
            throw new Error('gr_rule_disagrees_with_board_policy');
        placement.rule = rule;
    }
    for (const state of years.values())
        if (state.changed) {
            const ConfigurationJson = JSON.stringify(state.configuration);
            if (state.setting)
                await update(
                    db,
                    'AppStudentOnboardingSettings',
                    tenant,
                    state.setting.Id,
                    { ConfigurationJson, ...modified(operator) },
                );
            else
                await insert(db, 'AppStudentOnboardingSettings', [
                    {
                        ...audit(
                            tenant,
                            operator,
                            uuid5(state.year.Id, 'DDVS:onboarding-settings'),
                        ),
                        AcademicYearId: state.year.Id,
                        SchemaVersion: 1,
                        ConfigurationJson,
                    },
                ]);
        }
    for (const placement of placements.values()) {
        const { rule, year } = placement,
            rules = years.get(year.Id).rules,
            id = seriesId(tenant, year.Id, rule, rules);
        if (!series.has(id)) {
            const short =
                year.Name.match(/\d{2,4}/g)
                    ?.map((part) => part.slice(-2))
                    .join('-') ?? year.Name;
            const parts = (rule.formatPattern ?? '{PREFIX}{SEQUENCE}{SUFFIX}')
                .replaceAll('{PREFIX}', rule.prefix ?? '')
                .replaceAll('{SUFFIX}', rule.suffix ?? '')
                .replaceAll('{YEAR_SHORT}', short)
                .replaceAll('{YEAR}', year.Name)
                .split('{SEQUENCE}');
            if (
                parts.length !== 2 ||
                parts.some((part) => /[{}]/.test(part) || part.length > 40)
            )
                throw new Error('invalid_gr_pattern');
            const start = BigInt(rule.startingNumber ?? 1),
                maximum = rule.maximumNumber
                    ? BigInt(rule.maximumNumber)
                    : null,
                padding = rule.padding ?? 6;
            if (
                start < 1n ||
                (maximum !== null && maximum < start) ||
                !Number.isInteger(padding) ||
                padding < 1 ||
                padding > 20
            )
                throw new Error('invalid_gr_sequence_limits');
            const config = {
                Name: (rule.name ?? 'GR numbering rule').trim(),
                Prefix: parts[0].trim(),
                Suffix: parts[1].trim(),
                Padding: padding,
                MaximumSequence: maximum?.toString() ?? null,
            };
            let current = await one(
                db,
                'SELECT * FROM "AppStudentIdentifierSeries" WHERE "Id"=$1 FOR UPDATE',
                [id],
            );
            if (current) {
                if (
                    current.TenantId !== tenant ||
                    current.IsDeleted ||
                    !current.IsActive ||
                    current.IdentifierType !== 0 ||
                    new Date(current.EffectiveFrom) > new Date() ||
                    (current.EffectiveUntil &&
                        new Date(current.EffectiveUntil) < new Date())
                )
                    throw new Error('invalid_existing_gr_series');
                const next =
                    BigInt(current.NextSequence) > start
                        ? BigInt(current.NextSequence)
                        : start;
                const before = { ...current };
                current = {
                    ...current,
                    ...config,
                    NextSequence: next.toString(),
                    before,
                };
            } else {
                current = {
                    ...audit(tenant, operator, id),
                    ...config,
                    AcademicYearId: year.Id,
                    StandardId: null,
                    IdentifierType: 0,
                    Code: `RULE-${id.replaceAll('-', '').toUpperCase()}`,
                    NextSequence: start.toString(),
                    EffectiveFrom: '1970-01-01',
                    IsActive: true,
                };
                await insert(db, 'AppStudentIdentifierSeries', [current]);
                event('entity_created', {
                    table: 'AppStudentIdentifierSeries',
                    id,
                    label: config.Name,
                });
                current.before = { ...current };
            }
            series.set(id, current);
        }
        placement.series = series.get(id);
    }
    return series;
}

async function targetState(db, tenant, source) {
    const existing = await rows(
        db,
        `SELECT s."Id",s."TenantId",s."ExtraProperties",s."IsDeleted",s."GrNumber",s."FirstName",s."MiddleName",s."LastName",a."DateOfBirth",a."Id" IS NOT NULL AS additional,c."Id" IS NOT NULL AS contact,f."Id" IS NOT NULL AS family FROM "AppStudents" s LEFT JOIN "AppStudentAdditionalDetails" a ON a."Id"=s."Id" AND a."TenantId"=s."TenantId" AND NOT a."IsDeleted" LEFT JOIN "AppStudentContactDetails" c ON c."Id"=s."Id" AND c."TenantId"=s."TenantId" AND NOT c."IsDeleted" LEFT JOIN "StudentFamilyDetails" f ON f."Id"=s."Id" AND f."TenantId"=s."TenantId" AND NOT f."IsDeleted" WHERE s."TenantId"=$1 OR s."Id"=ANY($2::uuid[])`,
        [tenant, source.entries.map((entry) => studentId(tenant, entry.row))],
    );
    const enrollments = await rows(
        db,
        `SELECT "Id","StudentId","AcademicYearId","DivisionId","RollNumber","IsActive","IsDeleted" FROM "AppStudentEnrollments" WHERE "TenantId"=$1`,
        [tenant],
    );
    const identifiers = new Map(
        ['AdharNo', 'PennNo', 'ApparId', 'AadhaarHash'].map((field) => [
            field,
            new Set(),
        ]),
    );
    for (const item of await rows(
        db,
        'SELECT "AdharNo","PennNo","ApparId" FROM "AppStudentAdditionalDetails" WHERE "TenantId"=$1',
        [tenant],
    ))
        for (const field of ['AdharNo', 'PennNo', 'ApparId'])
            if (item[field]) identifiers.get(field).add(item[field]);
    for (const item of await rows(
        db,
        'SELECT "AadhaarHash","PenNumber","ApaarId" FROM "AppStudentIdentityCompliances" WHERE "TenantId"=$1',
        [tenant],
    )) {
        if (item.AadhaarHash)
            identifiers.get('AadhaarHash').add(item.AadhaarHash.toLowerCase());
        if (item.PenNumber) identifiers.get('PennNo').add(item.PenNumber);
        if (item.ApaarId) identifiers.get('ApparId').add(item.ApaarId);
    }
    const reservations = await one(
        db,
        'SELECT EXISTS (SELECT 1 FROM "AppStudentIdentifierAllocations" WHERE "TenantId"=$1) AS any',
        [tenant],
    );
    const profiles = new Set(
        existing
            .filter(
                (item) =>
                    item.TenantId === tenant &&
                    item.DateOfBirth &&
                    !parseJson(item.ExtraProperties)?.LegacyStudentImport,
            )
            .map((item) =>
                profileKey(
                    item.FirstName,
                    item.MiddleName,
                    item.LastName,
                    day(item.DateOfBirth),
                ),
            ),
    );
    const pendingHistoricalReviews = new Set(
        (
            await rows(
                db,
                'SELECT "StudentId" FROM "AppStudentRecordLegacyOverrides" WHERE "TenantId"=$1 AND "Status"=\'Pending\' AND NOT "IsDeleted"',
                [tenant],
            )
        ).map((item) => item.StudentId),
    );
    return {
        students: new Map(existing.map((item) => [item.Id, item])),
        enrollments: new Map(
            enrollments.map((item) => [
                `${item.StudentId}:${item.AcademicYearId}`,
                item,
            ]),
        ),
        occupied: new Set(
            enrollments
                .filter(
                    (item) =>
                        item.IsActive &&
                        item.DivisionId &&
                        item.RollNumber != null,
                )
                .map(
                    (item) =>
                        `${item.AcademicYearId}:${item.DivisionId}:${item.RollNumber}`,
                ),
        ),
        identifiers,
        profiles,
        pendingHistoricalReviews,
        emptyTenant: existing.length === 0 && !reservations.any,
    };
}

function nextGr(series) {
    const sequence = BigInt(series.NextSequence);
    if (
        sequence < 1n ||
        sequence >= 9223372036854775807n ||
        (series.MaximumSequence !== null &&
            sequence > BigInt(series.MaximumSequence))
    )
        throw new Error('gr_sequence_exhausted');
    const gr = `${series.Prefix}${sequence.toString().padStart(series.Padding, '0')}${series.Suffix}`;
    if (gr.length > 100) throw new Error('gr_number_too_long');
    series.NextSequence = (sequence + 1n).toString();
    return gr;
}

function grReservationKey(placement, gr) {
    const { policy, board, medium, stage } = placement;
    const prefix = `${board.Type === 0 ? 'CBSE' : 'GSEB'} - ${medium.Name} - `;
    const name = stage.Name.toLowerCase().startsWith(prefix.toLowerCase())
        ? stage.Name.slice(prefix.length)
        : stage.Name;
    const section = policy.IsBoardWide ? '' : name.trim().toLowerCase();
    const numeric =
        /^[+-]?\d+$/.test(gr.trim()) &&
        Number(gr) >= -2147483648 &&
        Number(gr) <= 2147483647;
    return JSON.stringify([
        policy.BoardKey,
        section,
        numeric ? String(Number(gr)) : gr,
    ]);
}

async function insertPlans(db, plans) {
    for (const table of tableOrder)
        await insert(
            db,
            table,
            plans.flatMap((plan) =>
                plan.records.has(table) ? [plan.records.get(table)] : [],
            ),
        );
}

async function persistBatch(db, plans, event, results) {
    if (!plans.length) return;
    await db.query('SAVEPOINT student_batch');
    try {
        await insertPlans(db, plans);
        await db.query('RELEASE SAVEPOINT student_batch');
        for (const plan of plans) {
            results.created++;
            results.migrationVerified++;
            event('student_staged', {
                record: plan.record,
                id: plan.id,
                status: 'created',
                ...plan.placement,
            });
        }
    } catch (error) {
        await db.query('ROLLBACK TO SAVEPOINT student_batch');
        await db.query('RELEASE SAVEPOINT student_batch');
        if (['40001', '40P01', '55P03', '57014'].includes(error.code))
            throw error;
        if (plans.length > 1) {
            const middle = Math.floor(plans.length / 2);
            await persistBatch(db, plans.slice(0, middle), event, results);
            await persistBatch(db, plans.slice(middle), event, results);
        } else {
            results.failed++;
            event('student_failed', {
                record: plans[0].record,
                id: plans[0].id,
                error: safeError(error),
            });
        }
    }
}

function verifyExisting(tenant, state, entry, placement, existing) {
    const ref = parseJson(existing.ExtraProperties)?.LegacyStudentImport;
    if (
        existing.TenantId !== tenant ||
        existing.IsDeleted ||
        ref?.Organization !== entry.row.Organization ||
        ref?.Code !== entry.row.Code ||
        !existing.GrNumber
    )
        throw new Error('existing_student_identity_conflict');
    const enrollment = state.enrollments.get(
        `${existing.Id}:${placement.year.Id}`,
    );
    if (!enrollment || enrollment.IsDeleted)
        throw new Error('existing_student_missing_year_enrollment');
    if (!existing.additional || !existing.contact || !existing.family)
        throw new Error('existing_student_incomplete_profile');
    return ref;
}

async function capacityCheck(db, tenant, operator, placements, event) {
    const totals = await rows(
        db,
        `SELECT "AcademicYearId","DivisionId",count(*)::int AS total FROM "AppStudentEnrollments" WHERE "TenantId"=$1 AND "IsActive" AND NOT "IsDeleted" GROUP BY "AcademicYearId","DivisionId"`,
        [tenant],
    );
    const counts = new Map(
        totals.map((item) => [
            `${item.AcademicYearId}:${item.DivisionId}`,
            item.total,
        ]),
    );
    for (const placement of placements.values()) {
        const division = placement.division;
        const count = counts.get(`${placement.year.Id}:${division.Id}`) ?? 0;
        if (count <= division.Strength) continue;
        if (count > 500) throw new Error('division_maximum_capacity_exceeded');
        if (division.RoomId) {
            const room = await one(
                db,
                'SELECT "Capacity" FROM "academic_Rooms" WHERE "TenantId"=$1 AND "Id"=$2 AND NOT "IsDeleted"',
                [tenant, division.RoomId],
            );
            if (!room || count > room.Capacity)
                throw new Error(
                    `assigned_room_capacity_exceeded:${division.Id}`,
                );
        }
        await update(db, 'academic_Divisions', tenant, division.Id, {
            Strength: count,
            ...modified(operator),
        });
        event('division_capacity_expanded', {
            id: division.Id,
            from: division.Strength,
            to: count,
        });
        division.Strength = count;
    }
}

export async function migrate({ source, analysis, options, event }) {
    const { tenant, operator, database, apply, batchSize } = options;
    const dsn = process.env.STUDENT_IMPORT_DSN;
    const db = new pg.Client({
        ...(dsn ? { connectionString: dsn } : {}),
        application_name: 'shikshamitra-student-migration-js',
        connectionTimeoutMillis: 10000,
    });
    const results = {
        created: 0,
        skipped: 0,
        skippedPendingReview: 0,
        migrationVerified: 0,
        failed: 0,
        withheldRolls: 0,
        committed: false,
    };
    let connected = false,
        transaction = false;
    try {
        await db.connect();
        connected = true;
        const actual = await one(db, 'SELECT current_database() AS name');
        if (actual.name !== database)
            throw new Error('connected_database_name_mismatch');
        await db.query('BEGIN ISOLATION LEVEL SERIALIZABLE');
        transaction = true;
        await db.query("SET LOCAL lock_timeout='15s'");
        await db.query("SET LOCAL statement_timeout='120s'");
        await db.query("SET LOCAL TIME ZONE 'UTC'");
        await verifySchema(db);
        if (
            !(await one(
                db,
                'SELECT 1 FROM "AbpTenants" WHERE "Id"=$1 AND "IsActive" AND NOT "IsDeleted"',
                [tenant],
            ))
        )
            throw new Error('unknown_or_inactive_target_tenant');
        if (
            !(await one(
                db,
                'SELECT 1 FROM "AbpUsers" WHERE "TenantId"=$1 AND "Id"=$2 AND NOT "IsDeleted" AND "IsActive"',
                [tenant, operator],
            ))
        )
            throw new Error('operator_is_not_active_target_tenant_user');
        if (
            !(await one(
                db,
                `SELECT 1 FROM "AbpUserRoles" ur JOIN "AbpRoles" r ON r."Id"=ur."RoleId" AND r."TenantId"=ur."TenantId" WHERE ur."TenantId"=$1 AND ur."UserId"=$2 AND lower(r."Name")='admin'`,
                [tenant, operator],
            ))
        )
            throw new Error('verified_migration_requires_tenant_admin');
        await db.query('SELECT app_student_gr_lock($1)', [tenant]);
        event('database_verified', {
            database,
            tenant,
            mode: apply ? 'apply' : 'preview',
        });
        const placements = await ensureSetup(
            db,
            tenant,
            operator,
            analysis.placements,
            event,
        );
        const series = await ensureNumbering(
            db,
            tenant,
            operator,
            placements,
            event,
        );
        const state = await targetState(db, tenant, source);
        const reservedGrs = new Set();
        for (
            let offset = 0;
            offset < source.entries.length;
            offset += batchSize
        ) {
            const batch = source.entries.slice(offset, offset + batchSize),
                plans = [];
            for (const entry of batch) {
                const id = studentId(tenant, entry.row),
                    placement = placements.get(entry.canonicalPlacement);
                try {
                    const existing = state.students.get(id);
                    if (existing) {
                        const ref = verifyExisting(
                            tenant,
                            state,
                            entry,
                            placement,
                            existing,
                        );
                        if (ref.SourceSha256 !== source.hash)
                            event('student_warning', {
                                record: entry.record,
                                code: 'existing_student_source_hash_changed',
                            });
                        results.skipped++;
                        const pendingReview =
                            state.pendingHistoricalReviews.has(id);
                        if (pendingReview) results.skippedPendingReview++;
                        event('student_skipped', {
                            record: entry.record,
                            id,
                            reason: 'existing_verified_migration_identity',
                            pendingReview,
                        });
                        continue;
                    }
                    if (
                        state.profiles.has(
                            profileKey(
                                entry.row.FirstName,
                                entry.row.MiddleName,
                                entry.row.LastName,
                                dateOf(entry.row.DateOfBirth),
                            ),
                        )
                    )
                        throw new Error(
                            'possible_existing_student_name_and_birth_date_match',
                        );
                    let roll = Number(entry.row.RollNo) || null;
                    const rollKey = `${placement.year.Id}:${placement.division.Id}:${roll}`;
                    if (
                        entry.row.StatusName === 'Active' &&
                        roll != null &&
                        state.occupied.has(rollKey)
                    ) {
                        roll = null;
                        results.withheldRolls++;
                        event('student_warning', {
                            record: entry.record,
                            code: 'roll_conflict_withheld',
                        });
                    }
                    let gr;
                    for (let attempt = 0; attempt < 10000; attempt++) {
                        gr = nextGr(placement.series);
                        if (reservedGrs.has(grReservationKey(placement, gr))) {
                            gr = null;
                            continue;
                        }
                        if (state.emptyTenant) break;
                        await db.query('SAVEPOINT check_gr');
                        try {
                            await db.query(
                                'SELECT app_student_gr_assert_available($1,$2,$3,$4,$5)',
                                [
                                    tenant,
                                    id,
                                    placement.board.Id,
                                    placement.stage.Id,
                                    gr,
                                ],
                            );
                            await db.query('RELEASE SAVEPOINT check_gr');
                            break;
                        } catch (error) {
                            await db.query('ROLLBACK TO SAVEPOINT check_gr');
                            await db.query('RELEASE SAVEPOINT check_gr');
                            if (
                                error.code !== '23505' ||
                                error.constraint !== 'UX_StudentGrNumberScope'
                            )
                                throw error;
                            gr = null;
                        }
                    }
                    if (!gr) throw new Error('gr_sequence_conflict_limit');
                    const plan = buildRecords({
                        tenant,
                        operator,
                        sourceHash: source.hash,
                        entry,
                        placement,
                        gr,
                        roll,
                        withheld: analysis.withheld,
                        targetIdentifiers: state.identifiers,
                    });
                    reservedGrs.add(grReservationKey(placement, gr));
                    for (const [field, raw] of Object.entries(plan.identity))
                        state.identifiers.get(field).add(raw);
                    if (entry.row.StatusName === 'Active' && roll != null)
                        state.occupied.add(rollKey);
                    plans.push(plan);
                } catch (error) {
                    if (
                        ['40001', '40P01', '55P03', '57014'].includes(
                            error.code,
                        )
                    )
                        throw error;
                    results.failed++;
                    event('student_failed', {
                        record: entry.record,
                        id,
                        error: safeError(error),
                    });
                }
            }
            await persistBatch(db, plans, event, results);
            event('progress', {
                processed: offset + batch.length,
                total: source.entries.length,
                ...results,
            });
        }
        if (results.failed)
            throw new Error('student_errors_require_correction');
        if (results.withheldRolls && apply && !options.acceptIssues)
            throw new Error('target_roll_conflicts_require_acknowledgement');
        await capacityCheck(db, tenant, operator, placements, event);
        for (const current of series.values()) {
            const values = {
                Name: current.Name,
                Prefix: current.Prefix,
                Suffix: current.Suffix,
                Padding: current.Padding,
                MaximumSequence: current.MaximumSequence,
                NextSequence: current.NextSequence,
            };
            if (
                Object.entries(values).some(
                    ([field, value]) => value !== current.before[field],
                )
            )
                await update(
                    db,
                    'AppStudentIdentifierSeries',
                    tenant,
                    current.Id,
                    { ...values, ...modified(operator) },
                );
        }
        if (apply) {
            await db.query('COMMIT');
            results.committed = true;
        } else await db.query('ROLLBACK');
        transaction = false;
        event(apply ? 'committed' : 'preview_rolled_back', results);
        return results;
    } catch (error) {
        if (transaction) {
            try {
                await db.query('ROLLBACK');
                event('transaction_rolled_back', results);
            } catch {
                event('transaction_outcome_unknown', { ...results });
            }
        }
        throw error;
    } finally {
        if (connected) await db.end();
    }
}
