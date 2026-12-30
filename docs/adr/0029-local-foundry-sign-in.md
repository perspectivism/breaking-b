# 0029: Signing in to Foundry from a local instance

- **Status:** Accepted
- **Date:** 2026-12-10
- **Affected scope:** AI-10, DS-18, SEC-02; B10

## Contents

- [Context and problem statement](#context-and-problem-statement)
- [Considered options](#considered-options)
- [Decision outcome](#decision-outcome)
- [Browser sign-in](#browser-sign-in)
- [Verified facts](#verified-facts)
- [Related](#related)

## Context and problem statement

A local instance (Docker Compose, including the dev container on Windows Subsystem for Linux (WSL), Linux and macOS hosts) calls Microsoft Foundry with Microsoft Entra ID, never a key (AI-10). The API container cannot see a sign-in made on the host. Spec 2 section 30 item 17 requires a runtime identity separate from the provisioning account, an explicit sign-in by the operator, no host credential mount, and no Foundry credential or token in `.env`, logs or images.

## Considered options

1. **Device-code sign-in inside the API container.** An operator command in the API image signs in as the runtime identity; the token cache lives in a named Docker volume.
2. **Mount the host's Azure command-line interface (CLI) cache.** Rejected: it exposes the refresh tokens of every cached account and needs the Azure CLI in the image.
3. **A service principal with a certificate.** Rejected: a private key to distribute, protect and rotate.
4. **A service principal with a client secret.** Rejected: a secret in `.env` or a file, which the design forbids.
5. **Browser sign-in with a redirect to the container.** Rejected at first, for needing a published port; [added on 2026-12-29](#browser-sign-in).

## Decision outcome

**Option 1.**

- **Sign-in:** the operator runs `docker compose exec app dotnet BreakingB.Worker.dll ai sign-in` (the image has no shell). It uses `DeviceCodeCredential` for the scope `https://ai.azure.com/.default` and prints the code to that terminal only, never to the log. It saves the token cache and the `AuthenticationRecord` (account and tenant, no token) as two files in the `foundry-sign-in` volume, named by `Foundry:SignIn:Directory`.
- **Use:** the API loads the record and asks only for silent tokens (`DisableAutomaticAuthentication`), so a server request never starts a sign-in. Tokens renew silently while the refresh token is valid.
- **Unavailable:** with no record, or when silent renewal fails (expiry, password change, Conditional Access), AI is unavailable with "Sign in to Foundry again" on the Status page; pricing is unaffected. A tenant that blocks device-code sign-in uses the [browser](#browser-sign-in).
- **Sign-out:** `ai sign-out` deletes the cache and the record; `ai-setup.sh --remove` also removes the volume, after removing every container that mounts it (`app`, `credentials`, `ingest`), since Docker keeps a volume any container uses. It does not end the account's sessions at Microsoft: that takes an Entra role the operator may lack and would sign the account out of everything else, while the role and resource the script made are gone; it says how to do it instead.
- **Cache storage:** containers have no operating-system keyring, so Breaking B writes the cache itself through `UnsafeTokenCacheOptions`, unencrypted, as a file only the app user can read, replaced whole on each change. Anyone who can read the volume, including a host administrator, can obtain tokens as the signed-in account. Docs say so, and say that an account with more than the Foundry User role gives the instance that much more.
- **Runtime identity:** `ai-setup.sh` grants the Foundry User role, pinned by its role definition ID, on the one Foundry resource to a principal the operator names, and refuses the provisioning account (AI-10). The verification in AI-10 step 7 is `ai check`: one real call to each role's deployment, made after `ai sign-in`, which also compares the signed-in object ID with the configured runtime identity (`Foundry:RuntimeObjectId`); the Status page shows the same comparison (DS-18). The object ID is the `oid` claim of a token for the Foundry scope, read without keeping or showing the token. Microsoft documents access tokens as meant for their resource, not for clients to read, so a token that cannot be read gives "could not be read", and the check fails only while a runtime identity is configured.
- **Access keys:** a resource `ai-setup.sh` creates accepts Entra sign-in only (`disableLocalAuth`). It changes no resource the operator already had, which other programs may use with a key; it says so when keys are on.
- **Application:** the Azure software development kit (SDK) development application by default; `--client-id` accepts a public client the tenant registered, for tenants that block the default.

In Azure the credential stays the pod's workload identity ([ADR 0012](0012-foundry.md)).

### Consequences

- Good: no host credential, key or certificate; the operator sees and controls the sign-in.
- Bad: the unencrypted cache in a volume; a sign-in again after the refresh token expires; a tenant that blocks device code needs a browser on the computer that runs Breaking B.
- Unconfirmed: B10 builds and tests this with a fake credential. A real sign-in, renewal and sign-out run at the host test or P4, and this ADR is updated with the result.

## Browser sign-in

Added on 2026-12-29 (maintainer): Microsoft's security defaults block device codes, in every tenant created since July 1, 2026. `ai-setup.sh` now signs in through the browser, and with a code under `--device-code`.

- **Library:** the Microsoft Authentication Library (MSAL), which Azure.Identity brings: the authorization code flow with Proof Key for Code Exchange (PKCE). Azure.Identity's own browser credential can only start a browser, which a container lacks; MSAL lets the caller [show the address instead](https://learn.microsoft.com/dotnet/api/microsoft.identity.client.systemwebviewoptions.openbrowserasync). Its `ICustomWebUi` would avoid the relay below, but [Microsoft is retiring it](https://learn.microsoft.com/dotnet/api/microsoft.identity.client.extensibility.icustomwebui).
- **Application:** the same default client, for which Azure.Identity also uses `http://localhost`. Entra [ignores the port of a loopback address](https://learn.microsoft.com/entra/identity-platform/reply-url#localhost-exceptions), so nothing is registered. A client given with `--client-id` needs that redirect address.
- **Port:** `docker compose run` starts a container only for the sign-in and publishes one port of 8400 to 8409 on 127.0.0.1; the running app publishes nothing new. MSAL listens on the container's own loopback address, which a published port does not reach, so the command relays to it.
- **Kept as before:** the command writes the same two files, with the account record in Azure.Identity's format, so the app renews the sign-in as it does one made with a code. A test signs in this way and renews through Azure.Identity.
- **Limit:** the browser must be on the computer that runs Docker; otherwise use `--device-code`.
- **Unconfirmed:** tested against a stand-in for Microsoft; a sign-in on the real page is part of DS-18.

## Verified facts

Microsoft Learn, retrieved 2026-12-10:

- [Authentication in Foundry](https://learn.microsoft.com/azure/foundry/concepts/authentication-authorization-foundry): Entra tokens are scoped to `https://ai.azure.com/.default`.
- [Foundry role-based access control](https://learn.microsoft.com/azure/foundry/concepts/rbac-foundry): Foundry User (formerly Azure AI User), role definition ID `53ca6127-db72-4b80-b1b0-d745d6d5456d`, is the least-privilege data-plane role; roles starting with "Cognitive Services" are not for Foundry. The [keyless authentication](https://learn.microsoft.com/azure/foundry/foundry-models/how-to/configure-entra-id) page still names Cognitive Services User for model inference; the real call at the host test settles which role is needed.
- [`TokenCachePersistenceOptions.UnsafeAllowUnencryptedStorage`](https://learn.microsoft.com/dotnet/api/azure.identity.tokencachepersistenceoptions.unsafeallowunencryptedstorage): without operating-system encryption, the library writes no cache unless this is set; [`UnsafeTokenCacheOptions`](https://learn.microsoft.com/dotnet/api/azure.identity.unsafetokencacheoptions) lets the application store the cache bytes itself.
- [Access token claims](https://learn.microsoft.com/entra/identity-platform/access-token-claims-reference#payload-claims): `oid` is the immutable object ID of the user or service principal the token was issued for.
- [Permissions - List For Resource Group](https://learn.microsoft.com/rest/api/authorization/permissions/list-for-resource-group) (API version 2022-04-01): the actions and not-actions the caller holds in a resource group; `ai-setup.sh` reads it to check that the account may assign roles before it gives one. There is no such list for a subscription, so a new group is created first and deleted again if the account may not.
- [`DeviceCodeCredentialOptions.ClientId`](https://learn.microsoft.com/dotnet/api/azure.identity.devicecodecredentialoptions.clientid): when not set, users sign in to an Azure development application.

Microsoft Learn, retrieved 2026-12-29:

- [Security defaults](https://learn.microsoft.com/entra/fundamentals/security-defaults#block-device-code-flow): they block the device code flow, in all new tenants from July 1, 2026.

## Related

- [ADR 0012: Foundry through the OpenAI .NET library](0012-foundry.md)
- [AI features](../specification/ai.md#local-sign-in)
