---
module: hr
domain: notification-channels
content_type: Reference
status: canonical
updated_on: 2026-12-25
owner: backend-team
audience: humans-and-agents
---

# Prepare HR delivery channels

[HR events](../workflows.md#hr-notifications) support in-app delivery and optional email.
WhatsApp and SMS are planning items only.
Supplying credentials does not activate either channel for HR.
Use a separate school and synthetic recipients for acceptance checks.
Keep values in the deployment secret store and give the team references only.
Never put live keys in frontend variables, Git, tickets or the HR screen.

## Email

- [ ] Identify the school, the enabled SMTP provider and the operator who can change HR event settings.
- [ ] Confirm host, port, secure transport, authentication method, credential reference, sender address and display name.
- [ ] Check the notification worker, school pause setting, application link origin and consent requirement.
- [ ] Enable an eligible event and verify the recipient's active login address with a synthetic account.
- [ ] Verify the inbox link, provider acceptance and mailbox receipt separately.
      The automated [loopback check](../testing.md#hr-event-notification-checks) exercises local SMTP only.

## WhatsApp

The shared [Meta provider route](../../../../src/ShikshaMitra.Application/Communication/Notifications/WhatsAppProviderRoute.cs) reads these settings.
The names in angle brackets are placeholders.
Use the tenant GUID without hyphens for `<tenantN>`.
Use a non-secret name for `<reference>` that matches the school's provider record.

- [ ] Supply the Meta app identifier for administration, WhatsApp business account ID `<businessId>`, sending phone number ID `<phoneId>` and display number.
- [ ] Identify the school provider record for `Meta WhatsApp Cloud API`, including its ID, secret reference and account configuration with schema version 1, phone number ID and business account ID.
- [ ] Choose the supported version for `Notifications:WhatsApp:GraphApiVersion`.
- [ ] Provision the sending token at `Notifications:WhatsApp:Tenants:<tenantN>:AccessTokens:<reference>`.
- [ ] Provide separate secret references for `Notifications:WhatsApp:Webhook:AppSecret` and `Notifications:WhatsApp:Webhook:VerificationToken`.
- [ ] Register the [callback](../../../../src/ShikshaMitra.HttpApi/Controllers/Communication/Notifications/WhatsAppNotificationWebhookController.cs) at `https://<api-host>/api/communication/notifications/providers/whatsapp/webhook`.
- [ ] Map `Notifications:WhatsApp:Webhook:Accounts:<businessId>:<phoneId>:TenantId` and the sibling `ProviderSettingId` to the intended school and provider record.
- [ ] Supply approved template names, IDs, languages and parameter mappings for each selected event.
      The [shared template binding](../../../../src/ShikshaMitra.Application/Communication/Notifications/WhatsAppApprovedTemplates.cs) checks the account, revision, approval and last sync.

## SMS

Provider selection is open.
These are proposed handoff fields and have no runtime configuration binding.

- [ ] Choose `<smsProvider>` and supply the account ID, region, API origin and sandbox details.
- [ ] Provide the API key or token reference, any signing secret reference, and the sending number or sender ID.
- [ ] Confirm destination countries, provider registration and any applicable entity, sender and content template IDs, including DLT details if applicable.
- [ ] Supply approved text and language per event, variable order, message length limits and multi-part pricing.
- [ ] Supply callback registration details, receipt authentication method, provider status codes, quota and retry rules.

## Before activation

1. Agree on a small pilot list of events, spending limits and responsible contacts.
2. Implement HR channel eligibility, verified phone lookup and opt-in checks for the active school account.
   Recheck access and opt-outs at delivery and retain the separate payslip email flow.
3. Use approved minimal wording and authenticated record links.
   Exclude private reasons, pay amounts, attachments and appraisal results.
4. For SMS, implement the missing provider adapter, template support, delivery policy and receipt handling in the shared queue.
   For WhatsApp, reuse the shared route and approved bindings.
5. Check tenant isolation, duplicate callbacks, expired credentials, revoked consent, throttling, retries and uncertain receipts before enabling controls.
   Do not silently fall back to another paid channel.
6. Enable one test school first and verify a pause stops further sends before widening the rollout.
