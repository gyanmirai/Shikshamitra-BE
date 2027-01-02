# Privileged account recovery drill

Use synthetic identities in an isolated environment. Keep production sign-in and messaging disconnected. Assign an incident lead, an identity operator and a different approver. Use the school's established contact list to verify the requester. Record a case ID, role, environment, decision, timestamps, notification outcome and evidence location. Never record codes, keys, documents, browser traces, tokens or password values.

## User still has a saved recovery code

1. Have the owner enter the school code, username and password in the normal login screen. Host users leave the school code blank. Support must not type or view the credentials.
2. Choose **Use a recovery code**. The owner enters one unused code privately. Confirm the expected workspace opens. In the synthetic drill, sign out and check that a second attempt with that code fails.
3. If the original device may have been stolen, treat the factor as compromised. Escalate immediately to the incident lead. A recovery login does not invalidate the lost device. Follow the suspension path below.
4. For temporary loss, confirm access to the original device and a normal sign-in. For a routine replacement, check that the account has a confirmed email address under the owner's control. If the address is missing, unverified or compromised, escalate. Have the owner open **Two-step verification** and choose **Replace authenticator**. They need their current password and a separate unused recovery code. Starting the change consumes that code even if they cancel.
5. Verify the old device still works after cancellation. Start again with a fresh recovery code. Confirm the new app within ten minutes and save the new recovery codes. Verify a fresh sign-in, previous session rejection and previous recovery code rejection. Check the restricted identity log for `AuthenticatorReplaced`. Verify the queued change alert arrives at the confirmed email address and record delivery. Escalate delivery failure through a separate verified contact channel. Check the job worker and mail provider before rollout.

## Lost device, no working factor, or suspected takeover

1. Verify the school and account through its authorized administrator. Use a callback number from a previously verified directory. Do not accept a newly provided email address, phone number or password alone as proof. Stop if the requester asks to change contact information at the same time.
2. Have the operator suspend the affected login through the authorized identity administration workflow and revoke active grants. Check that a previously valid access token fails on the next protected API request and that refresh fails. Preserve the restricted audit trail. Do not delete the employee record.
3. Have the independent approver confirm the owner's identity through the school's established proofing process. Notify the owner through a previously verified channel. Record approval or denial. The approver cannot authorize their own recovery.
4. Keep the identity suspended throughout the assisted recovery below. Do not edit identity tables, disclose stored factors, disable the MFA policy, or use the ordinary password reset as proof of factor replacement. Escalate to the identity service owner if the workflow is unavailable.
5. Before closing the incident, verify new enrollment, fresh sign-in, previous device rejection and previous recovery code rejection. Confirm the user still has the intended school and role. Record every unverified step with an owner and a due date.

## Assisted recovery API

Use a separate opaque UUID for each case. Keep the mapping from that UUID to the verified owner and school in the restricted case system. Each request below is a POST under `/api/security/assisted-recovery/` in the same school context. Host accounts use the host context. Keep tickets in request bodies and out of browser history, telemetry, URLs and case notes.

1. After identity verification and suspension, an active enrolled member of the admin role with the identity user update permission sends `request` with `caseId`, `userId` and their current `twoFactorCode`. The account must already have MFA, a password and a confirmed email. Lockout must be enabled and no participant can be locked out. The operator passes the 20-minute review ticket to the independent approver through the approved private channel.
2. The second enrolled admin checks the same case and school independently. Send `decide` with the same identifiers, the review ticket in `ticket`, the second admin’s own `twoFactorCode` and a boolean `approve`. A denial consumes the request. Approval invalidates prior factors and sends a 15-minute owner ticket directly to the confirmed address. Neither admin receives that ticket from the API. If mail fails, keep the login suspended and restart with a new case.
3. The owner privately submits `begin` with the emailed `ticket` and current `password`. They enter the returned setup key into their authenticator. Send `confirm` with the new setup ticket and six-digit `code` within ten minutes. Store the ten returned backup codes privately. The API never reactivates the login. A lost setup ticket requires another approved case.
4. Correlate the identity security log actions for the request, decision and completion using the case UUID. Confirm delivery of the change notice. Recheck employment and any other suspension reasons before separately authorizing reactivation. Use the normal sign-in process to verify access. A failed or interrupted flow must never trigger automatic reactivation.

Use a synthetic mail sink for rehearsal. Verify shared data protection keys, confidential delivery, access to the restricted case system, and availability of two independent administrators before rollout. The API cannot establish that staff performed the offline identity checks.

## Emergency continuity exercise

Before the pilot, designate independent, named backup administrators for each required scope. Confirm each has its own enrolled authenticator and independently secured recovery material. Keep host and school administration separate. Do not create a shared password or a permanent MFA exception.

| Exercise | Required evidence |
|---|---|
| Primary administrator unavailable | A second authorized administrator signs in with their own MFA. The school liaison confirms continuity. |
| Wrong-school request | Operator rejects the request and records the escalation. No identity or grant changes. |
| Stolen session | Protected API and refresh reject the old credentials after suspension. No session material appears in evidence. |
| All authorized operators unavailable | Incident lead invokes the prearranged identity-provider escalation path. No access override. Record time to reach a verified contact. |
| Unexpected recovery request | Previously verified owner receives a warning through the authorized channel. Incident lead investigates before any change. |

Measure time from report to containment and to verified restoration. Compare with the school's agreed targets. A failed recovery or missing backup administrator blocks the affected pilot. A local automated test alone does not satisfy the exercise.

The design follows [OWASP guidance for changing authentication factors](https://cheatsheetseries.owasp.org/cheatsheets/Multifactor_Authentication_Cheat_Sheet.html#changing-mfa-factors) and [NIST guidance on recovery and notifications](https://pages.nist.gov/800-63-4/sp800-63b.html). Local identity and notification procedures still need approval from the responsible organization.
