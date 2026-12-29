import { createHash, randomUUID } from 'node:crypto';
import {
    dateOf,
    identifiers,
    phones,
    studentId,
    uuid5,
    validIdentifier,
    value,
} from './source.mjs';

export const tableOrder = [
    'StudentBankDetails',
    'StudentMedicalRecords',
    'StudentPreviousSchoolDetails',
    'StudentCommunicationDetails',
    'AppStudents',
    'AppStudentAdditionalDetails',
    'AppStudentContactDetails',
    'StudentFamilyDetails',
    'AppStudentEnrollments',
    'AppStudentStatusHistories',
    'AppStudentRecordLegacyOverrides',
    'AppStudentIdentityCompliances',
];
export const stamp = () => randomUUID().replaceAll('-', '');
export function audit(tenant, operator, id, aggregate = true) {
    return {
        Id: id,
        TenantId: tenant,
        CreatorId: operator,
        CreationTime: new Date().toISOString(),
        IsDeleted: false,
        ...(aggregate
            ? { ConcurrencyStamp: stamp(), ExtraProperties: '{}' }
            : {}),
    };
}

const mapFields = (row, mapping) =>
    Object.fromEntries(
        Object.entries(mapping).map(([column, source]) => [
            column,
            value(row, source),
        ]),
    );
const email = (raw) =>
    /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(raw ?? '') ? raw : null;
const enumOf = (raw, mapping, fallback = null) =>
    Object.hasOwn(mapping, raw) ? mapping[raw] : fallback;
const bankFields = {
    BankName: 'BankName',
    AccountNo: 'BankAccountNumber',
    BranchName: 'BankBranch',
    IFSCCode: 'BankIFSCCode',
    AccountHolderName: 'BankAccountHolderName',
};
const medicalFields = {
    BloodGroup: 'BloodGroup',
    Allergies: 'AllergyRemark',
    ChronicConditions: 'MajorIllnessRemark',
};
const schoolingFields = {
    SchoolName: 'PreviousSchool',
    LastClassAttended: 'PreviousStandard',
};
const contactOrder = [
    'ParentContactNo',
    'PresentContactNo',
    'WhatsAppContactNo',
    'PermanentContactNo',
    'StudentContactNo',
];
const parentFields = {
    FullName: 'Name',
    Occupation: 'Occupation',
    Email: 'Mail',
    ContactNo: 'ContactNo',
    Qualification: 'Qualification',
    Designation: 'Designation',
    Organization: 'Organization',
};
const sensitiveColumns = new Set([
    'AdhaarNumber',
    'FatherAdhaarNumber',
    'MotherAdhaarNumber',
    'PENNumber',
    'ApaarIdNumber',
    'UIDNumber',
    'PassportNumber',
    'BankAccountNumber',
    'BankIFSCCode',
    'BankName',
    'BankBranch',
    'BankAccountHolderName',
]);

export function addressValues(row, source) {
    let first =
        value(row, `${source}StreetOne`) || value(row, `${source}Address`);
    let second = value(row, `${source}StreetTwo`);
    const third = value(row, `${source}StreetThree`),
        city = value(row, `${source}City`),
        pin = value(row, `${source}ZipCode`);
    const state = row[`${source}State`]?.toUpperCase(),
        country = row[`${source}Country`]?.toUpperCase();
    if (![first, second, third, city, pin, state, country].some(Boolean))
        return null;
    if (first?.length > 100) {
        second = [first, second].filter(Boolean).join(', ');
        first = null;
    }
    const address = {
        BuildingNo: first,
        AreaLocalityRoadName: second,
        Landmark: third,
        City: city ?? '',
        Pincode: pin,
    };
    if (['GUJARAT', 'GUJRAT', 'GAJURAT'].includes(state))
        Object.assign(address, { State_Name: 'Gujarat', State_IsoCode: 'GJ' });
    if (state === 'ODISHA')
        Object.assign(address, { State_Name: 'Odisha', State_IsoCode: 'OD' });
    if (['INDIA', 'INDIAN'].includes(country))
        Object.assign(address, {
            Country_Name: 'India',
            Country_IsoCode: 'IN',
        });
    return address;
}

function communication(row) {
    const result = {};
    const addresses = [
        ['Present', 'LocalAddress'],
        ['Permanent', 'PermanentAddress'],
        ['Emergency', 'EmergencyAddress'],
    ].map(([source, target]) => {
        const address = addressValues(row, source);
        if (address)
            for (const [field, raw] of Object.entries(address))
                result[`${target}_${field}`] = raw;
        return address;
    });
    const emergency = phones(row.EmergencyContactNo)[0] ?? null;
    if (Object.keys(result).length || emergency)
        Object.assign(result, {
            IsPermanentSameAsLocal: Boolean(
                addresses[0] &&
                JSON.stringify(addresses[0]) === JSON.stringify(addresses[1]),
            ),
            IsEmergencySameAsLocal: Boolean(
                addresses[0] &&
                JSON.stringify(addresses[0]) === JSON.stringify(addresses[2]),
            ),
            EmergencyContactPhone: emergency,
        });
    return result;
}

function contacts(row) {
    const found = contactOrder.flatMap((field) =>
        phones(row[field]).map((number) => ({ field, number })),
    );
    const primary = found[0];
    const secondary = [
        'StudentContactNo',
        'PresentContactNo',
        'PermanentContactNo',
        'WhatsAppContactNo',
        'ParentContactNo',
    ]
        .flatMap((field) => found.filter((item) => item.field === field))
        .find((item) => item.number !== primary?.number);
    const local = addressValues(row, 'Present') ?? {};
    const region = Object.fromEntries(
        Object.entries(local).filter(([field]) =>
            /^(State|Country)_/.test(field),
        ),
    );
    return {
        fields: {
            PrimaryContactNo: primary?.number ?? '',
            SecondaryContactNo: secondary?.number ?? null,
            Email: email(row.StudentEmail),
            ...region,
        },
        provenance: {
            PrimaryContactSource: primary?.field ?? null,
            SecondaryContactSource: secondary?.field ?? null,
            StudentEmailSource: email(row.StudentEmail) ? 'StudentEmail' : null,
        },
    };
}

function birthplace(row) {
    const country = enumOf(row.BirthCountry?.toUpperCase(), {
        INDIA: 'India',
        INDIAN: 'India',
        CANADA: 'Canada',
    });
    const parts = [
        row.BirthPlace,
        row.BirthTaluka,
        row.BirthDistrict,
        row.BirthState,
        country,
    ].filter(Boolean);
    return (
        [
            ...new Map(
                parts.map((part) => [part.toLowerCase(), part]),
            ).values(),
        ].join(', ') || null
    );
}

function familyCaste(row) {
    const caste = row.FamilyCaste,
        sub = row.FamilySubCast;
    return caste && sub && caste.toLowerCase() !== sub.toLowerCase()
        ? `${caste} (Subcaste: ${sub})`
        : caste || sub || '';
}

function passingYear(row) {
    if (!row.PreviousSchool && !row.PreviousStandard) return null;
    const raw = row.PassingYear ?? '';
    const match = /^(\d{2}|\d{4})[-/](\d{2}|\d{4})$/.exec(
        raw.replaceAll(' ', ''),
    );
    if (match) {
        const first = Number(match[1]) + (match[1].length === 2 ? 2000 : 0);
        const second =
            Number(match[2]) +
            (match[2].length === 2 ? Math.floor(first / 100) * 100 : 0);
        if (second === first + 1 && first >= 1900 && first <= 2026)
            return `${first}-${second}`;
    }
    if (/^(?:19|20)\d{2}$/.test(raw) && Number(raw) <= 2026) return raw;
    return null;
}

const native = new Set([
    'Organization',
    'Batch',
    'Code',
    'FirstName',
    'MiddleName',
    'LastName',
    'ClassName',
    'DivisionName',
    'RollNo',
    'StatusName',
    'DateOfBirth',
    'Gender',
    'AdmissionDate',
    'AdmissionCategory',
    'AdmissionFormNumber',
    'AdmissionInquiryNumber',
    'BirthPlace',
    'BirthTaluka',
    'BirthDistrict',
    'BirthState',
    'BirthCountry',
    'FamilyCaste',
    'FamilySubCast',
    'CasteCategory',
    'Religion',
    'MotherTongue',
    'Nationality',
    'IsPysicalDeformity',
    'PysicalDeformityRemark',
    'PreviousSchool',
    'PreviousStandard',
    'PassingYear',
    'StudentEmail',
    'EmergencyContactNo',
    ...contactOrder,
    ...identifiers.map(([field]) => field),
    ...Object.values(bankFields),
    ...Object.values(medicalFields),
]);
for (const parent of ['Father', 'Mother'])
    for (const field of [
        ...Object.values(parentFields),
        'DateOfBirth',
        'AdhaarNumber',
    ])
        native.add(parent + field);
for (const source of ['Present', 'Permanent', 'Emergency'])
    for (const field of [
        'Address',
        'StreetOne',
        'StreetTwo',
        'StreetThree',
        'City',
        'State',
        'Country',
        'ZipCode',
    ])
        native.add(source + field);

export function columnCoverage(headers, populated) {
    return headers.map((column) => ({
        column,
        populated: populated[column] ?? 0,
        treatment: native.has(column)
            ? 'native_mapping'
            : sensitiveColumns.has(column)
              ? 'source_file_only'
              : 'legacy_metadata',
    }));
}

export function buildRecords({
    tenant,
    operator,
    sourceHash,
    entry,
    placement,
    gr,
    roll,
    withheld,
    targetIdentifiers,
}) {
    const { row, record } = entry;
    const id = studentId(tenant, row),
        year = placement.year.Id;
    const active = row.StatusName === 'Active';
    const detailsAudit = audit(tenant, operator, id, false);
    const records = new Map();
    const store = (table, values) => records.set(table, values);
    const contact = contacts(row);
    const original = Object.fromEntries(
        Object.entries(row).filter(
            ([field, raw]) =>
                raw &&
                !sensitiveColumns.has(field) &&
                (!native.has(field) ||
                    [
                        'BirthPlace',
                        'FamilyCaste',
                        'CasteCategory',
                        'Religion',
                        'MotherTongue',
                        'ParentContactNo',
                        'ParentEmail',
                        'LeftDate',
                        'LCDate',
                        'LeftReason',
                        'LCNumber',
                        'AdmissionDate',
                        'StudentEmail',
                        'PresentContactNo',
                        'PermanentContactNo',
                        'WhatsAppContactNo',
                    ].includes(field)),
        ),
    );
    const reference = {
        Organization: row.Organization,
        Code: row.Code,
        Batch: row.Batch,
        EntryDate: row.AdmissionDate,
        RecordTag: row.RecordTag,
        MappingVersion: 2,
        SourceSha256: sourceHash,
        CsvRecord: record,
        SourceFields: original,
        SourceContactMapping: contact.provenance,
    };
    if (Number(row.RollNo) && roll == null) {
        reference.OriginalRollNumber = Number(row.RollNo);
        reference.RollNumberImportStatus = 'WithheldExistingAssignment';
    }
    if (!active)
        Object.assign(reference, {
            LeftDate: row.LeftDate,
            LeavingCertificateNumber: value(row, 'LCNumber'),
            LeavingCertificateDate: value(row, 'LCDate'),
            LeavingReason: value(row, 'LeftReason'),
        });
    const student = {
        ...audit(tenant, operator, id),
        FirstName: row.FirstName,
        MiddleName: value(row, 'MiddleName'),
        LastName: value(row, 'LastName'),
        AcademicYearId: year,
        AcademicBoardId: placement.board.Id,
        AcademicMediumId: placement.medium.Id,
        AcademicMediumStageId: placement.stage.Id,
        StandardId: placement.standard.Id,
        DivisionId: placement.division.Id,
        GrNumber: gr,
        GrNo: /^\d+$/.test(gr) && Number(gr) <= 2147483647 ? Number(gr) : null,
        RollNo: roll,
        Status: active ? 6 : 8,
        AdmissionApprovalStatus: 1,
        ExtraProperties: JSON.stringify({ LegacyStudentImport: reference }),
    };
    for (const [table, relationship, fields] of [
        ['StudentBankDetails', 'BankDetailId', mapFields(row, bankFields)],
        [
            'StudentMedicalRecords',
            'MedicalRecordId',
            mapFields(row, medicalFields),
        ],
        [
            'StudentPreviousSchoolDetails',
            'PreviousSchoolDetailId',
            {
                ...mapFields(row, schoolingFields),
                AcademicYear: passingYear(row),
            },
        ],
        [
            'StudentCommunicationDetails',
            'CommunicationDetailId',
            communication(row),
        ],
    ]) {
        if (Object.values(fields).some(Boolean)) {
            store(table, { ...detailsAudit, ...fields });
            student[relationship] = id;
        }
    }
    store('AppStudents', student);
    const identity = {};
    for (const [field, target, size] of identifiers) {
        const raw = row[field];
        if (!validIdentifier(raw, size) || withheld.get(field).has(record))
            continue;
        if (
            targetIdentifiers.get(target).has(raw) ||
            (field === 'AdhaarNumber' &&
                targetIdentifiers
                    .get('AadhaarHash')
                    .has(createHash('sha256').update(raw).digest('hex')))
        )
            throw new Error(`existing_identity_conflict:${field}`);
        identity[target] = raw;
    }
    const category = Number(row.AdmissionCategory === 'RTE');
    const additional = {
        ...detailsAudit,
        ...identity,
        DateOfBirth: dateOf(row.DateOfBirth),
        Gender: enumOf(row.Gender, { Male: 0, Female: 1, Other: 2 }),
        RegistrationFormNo: value(row, 'AdmissionFormNumber'),
        Nationality: value(row, 'Nationality'),
        Category: category,
        InquiryNo: row.AdmissionInquiryNumber ?? '',
        FamilyCast: familyCaste(row),
        BirthPlace: birthplace(row),
        HaveDisability: enumOf(row.IsPysicalDeformity?.toUpperCase(), {
            TRUE: true,
            FALSE: false,
        }),
        DisabilityDetails: value(row, 'PysicalDeformityRemark'),
        CastCategory: enumOf(row.CasteCategory, {
            GENERAL: 0,
            OBC: 1,
            SC: 2,
            ST: 3,
        }),
        Religion: enumOf(row.Religion, { Hindu: 0, Muslim: 1, Sikh: 3 }),
        MotherTongue: enumOf(
            row.MotherTongue,
            {
                ENGLISH: 0,
                HINDI: 1,
                GUJARATI: 2,
                GUJRATI: 2,
                MARATHI: 3,
                TAMIL: 4,
                TELUGU: 5,
                KANNADA: 6,
                MALAYALAM: 7,
            },
            row.MotherTongue ? 8 : null,
        ),
        PreviousSchool: value(row, 'PreviousSchool'),
        LastClassPassed: value(row, 'PreviousStandard'),
        StudentRegistrationState: 0,
    };
    store('AppStudentAdditionalDetails', additional);
    store('AppStudentContactDetails', {
        ...detailsAudit,
        StudentId: id,
        ...contact.fields,
        Address1:
            value(row, 'PresentStreetOne') || value(row, 'PresentAddress'),
        Address2: value(row, 'PresentStreetTwo'),
        Address3: value(row, 'PresentStreetThree'),
        City: value(row, 'PresentCity'),
        Pincode: value(row, 'PresentZipCode'),
    });
    const family = { ...detailsAudit, SiblingStudentIds: '[]' };
    for (const parent of ['Father', 'Mother']) {
        const fields = Object.fromEntries(
            Object.entries(parentFields).map(([field, source]) => [
                field,
                value(row, parent + source),
            ]),
        );
        fields.Email = email(fields.Email);
        fields.ContactNo = phones(fields.ContactNo)[0] ?? null;
        const dob = dateOf(row[`${parent}DateOfBirth`]);
        fields.DateOfBirth = dob && dob >= '1900-01-01' ? dob : null;
        if (validIdentifier(row[`${parent}AdhaarNumber`], 12))
            fields.AadharNo = row[`${parent}AdhaarNumber`];
        if (Object.values(fields).some(Boolean)) fields.FullName ??= '';
        for (const [field, raw] of Object.entries(fields))
            family[`${parent}Details_${field}`] = raw;
    }
    store('StudentFamilyDetails', family);
    const admission = dateOf(row.AdmissionDate);
    store('AppStudentEnrollments', {
        ...audit(tenant, operator, uuid5(id, year)),
        StudentId: id,
        AcademicYearId: year,
        StandardId: placement.standard.Id,
        DivisionId: placement.division.Id,
        RollNumber: roll,
        IsActive: active,
        AttendancePlacementHistoryJson: '[]',
        AdmissionEffectiveDate:
            admission &&
            admission >= (placement.yearStart ?? entry.path.start) &&
            admission <= (placement.yearEnd ?? entry.path.end)
                ? admission
                : null,
    });
    if (!active)
        store('AppStudentStatusHistories', {
            Id: uuid5(id, 'legacy-left-status'),
            TenantId: tenant,
            StudentId: id,
            FromStatus: 6,
            ToStatus: 8,
            CreationTime: new Date().toISOString(),
            CreatorId: operator,
            Remarks: `Imported historical school exit dated ${row.LeftDate}.`,
        });
    store('AppStudentRecordLegacyOverrides', {
        ...audit(tenant, operator, uuid5(id, 'legacy-records-review')),
        StudentId: id,
        RequestedByUserId: operator,
        Status: 'MigrationVerified',
        DecidedByUserId: operator,
        DecidedAt: new Date().toISOString(),
        Reason: 'Historical student enrollment verified through an authorized DDVS CSV migration.',
        DecisionRemarks:
            'Source validation completed and the tenant administrator authorized the migration.',
        EvidenceReference: `DDVS CSV SHA256 ${sourceHash}; record ${record}`,
    });
    if (identity.PennNo || identity.ApparId || category)
        store('AppStudentIdentityCompliances', {
            ...audit(
                tenant,
                operator,
                uuid5(id, 'legacy-identity-compliance'),
                false,
            ),
            StudentId: id,
            AadhaarVerificationStatus: 0,
            PenNumber: identity.PennNo ?? null,
            ApaarId: identity.ApparId ?? null,
            ApaarConsentStatus: 0,
            ApaarVerificationStatus: identity.ApparId ? 1 : 0,
            UdiseSyncStatus: 0,
            RteStatus: Boolean(category),
            ScholarshipStatus: 0,
            CasteCertificateVerifiedStatus: 0,
        });
    return {
        records,
        id,
        record,
        identity,
        placement: {
            year: row.Batch,
            organization: row.Organization,
            class: row.ClassName,
            division: row.DivisionName,
            sourceStatus: row.StatusName,
        },
    };
}
