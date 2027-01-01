# ASVS Level 2 review register

Use the [review register](./asvs-level-2.csv) with the [OWASP ASVS 5.0.0 catalogue](https://github.com/OWASP/ASVS/releases/tag/v5.0.0). The register contains 70 Level 1 and 183 Level 2 IDs. Review actions are local prompts. Read each complete OWASP requirement before deciding whether it applies or has passed.

## Review status on 1 January 2027

| Status | Count | Next step |
|---|---:|---|
| Partial | 64 | Inspect the linked implementation, procedure or test. Verify remaining paths and deployed settings. |
| Open | 180 | Collect evidence or document why the requirement does not apply. |
| Scope review | 9 | Confirm whether GraphQL or WebRTC is used, including hosted integrations. |

All 253 decisions remain outstanding. The owner column proposes responsible teams. Assign a person and calendar date for each review before the pilot. Day 75 is the applicability checkpoint, Day 80 covers remaining Level 1 reviews and Day 85 covers remaining Level 2 reviews. Bring any release blocker forward.

## Evidence boundaries

- V1.3.1, V1.3.3 and V1.3.5 link the shared web rich-text sanitizer and real DOMPurify regression tests. These exercise formatting, executable markup, external CSS resource references and misleading classes or positioning. Review server-generated documents and messages, other interpreters and deployment policy before closing these requirements.
- V1.3.6 links the generic PDF asset allowlist, bounded response checks and shared public HTTPS connection restrictions exercised by PDF and web push tests. Verify AI and other configured provider destinations, outbound network policy and production settings before closing the requirement.
- V3.4.4 through V3.4.6 include frontend header checks. A minimal production build using the project configuration allowed a same-origin preview and blocked a second origin. Verify actual pages, error responses, embeds and proxy headers in staging. Framing policy leaves the script and resource policy review under V3.4.3 open.
- V5.2.3 links Office archive tests for expanded-size limits and forged entry lengths. Attendance workbook imports apply the same checks before parsing. Review other archive consumers and production resource budgets separately.
- V6.3.3 covers privileged sign-in tests. Check every account type, recovery and alternative sign-in path. Review browser access-token exposure in `Shikshamitra-FE/src/auth.ts` under V10.1.1.
- V6.1.2, V6.2.2 through V6.2.4, V6.2.11 and V6.2.12 have local password-policy evidence. See the password screening documentation and confirm corpus freshness, all active tenant policy settings and client entry points before closing them.
- V7.1.1, V7.2.2, V7.3.2 and V7.4.3 link local absolute-session lifetime and credential-change evidence. Verify all enabled grants, key-ring sharing, browser SSO reauthentication, legacy tokens and deployed clients.
- V7.4.1, V7.4.4 and V7.5.2 link password-confirmed global logout and the shared web account menu. Inventory, individual session revocation and all protected layouts require further review. V7.6.1 links the native browser cookie and authorization-code regression. Rehearse the deployed authorization-code and external identity flows before approval.
- V8 includes selected reports and school-approved support access. [Attendance database enforcement](./attendance-row-security.md) covers a pilot table only. Review other modules, workers and file stores separately.
- V11 and V14 link selected field protection, cache and retention controls. Confirm actual key custody, recovery, deletion, legal holds and processor handling.
- V15 and V16 include workflow definitions and exercises. Verify required checks, live log delivery and on-call acknowledgement independently.

## Reproduce the inventory check

Run from the backend checkout with Python 3.10 or later.

```sh
python scripts/testing/check-asvs-map.py --frontend ../Shikshamitra-FE
```

Paths are relative to their respective repository roots. Backend CI omits the frontend argument and only checks frontend path syntax. The offline check verifies the ID and level set, row structure, status and local file presence. It cannot assess evidence quality or execute the linked tests.

[OWASP source CSV](https://raw.githubusercontent.com/OWASP/ASVS/v5.0.0/5.0/docs_en/OWASP_Application_Security_Verification_Standard_5.0.0_en.csv) SHA-256 is `98c8fe911b9edb403af8ee05d3ce8201ecac2659e313b053890a62847cdcf680`. To reproduce the pinned inventory digest, retain rows whose L is 1 or 2, sort the complete `req_id=L` strings lexicographically, join with LF without a trailing newline and hash the UTF-8 bytes using SHA-256. Review catalogue changes explicitly before updating the pin.

## Release decision

Keep the independent assessment in restricted storage. Key each decision by version and requirement ID. Record both commit hashes, environment, reviewer, date, redacted evidence, result and gaps. Require a rationale for exclusions. Assign remediation owners and dates and record retests against the corrected candidate. Keep credentials, school records and private findings out of Git. An inventory check alone cannot approve a release.
