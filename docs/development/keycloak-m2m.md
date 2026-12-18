# Keycloak service accounts for website APIs

Phase 2 adds service-account access tokens to the existing API authorization
policies. Browser sessions continue through the separate confidential OIDC
client and website cookie. Enable bearer validation on the website before
switching a gateway to `ClientCredentials`.

## Website configuration

| Setting | Value |
| --- | --- |
| `ApiBearer:Enabled` | Defaults to `false`. Set to `true` to accept JWTs. |
| `ApiBearer:Authority` | Exact Keycloak realm issuer, including the realm path. |
| `ApiBearer:MetadataAddress` | Optional discovery URL override. The website uses discovery and JWKS and pins token issuer validation to the configured authority. |
| `ApiBearer:RequireHttpsMetadata` | Defaults to `true`. A local fixture can explicitly use HTTP. |
| `ApiBearer:ValidAudience`, `ApiBearer:ValidAudiences` | Configure a dedicated API audience or an array of accepted API audiences. Keep the browser OIDC client ID separate. |
| `ApiBearer:LegacySourceOwners` | Optional map of exact Keycloak service-account subjects to the IDs of their existing API-key source reservations. |

The API requires a signed, unexpired token with the configured issuer and
audience. It uses exact scope names from space-delimited or repeated `scope`
and `scp` claims. Protected routes return 401 for absent or invalid credentials
and 403 for valid credentials without the necessary permission.

Legacy system and user keys continue to use `X-Api-Key`. Keys whose registered
plaintext starts with `hvo_` can also use `Authorization: Bearer`. Send one
credential per request. The owner migration defaults existing owners to enabled.
A User key requires a current, enabled owner on every request. Disabling
the owner or deleting it (which clears `OwnerId`) returns 401 without updating
`LastUsedAt`, even when the gateway uses a key with cached claims. Restore an
enabled owner association or issue a replacement for any orphaned User key.
The key's active flag, scope and expiry still apply. System keys can remain ownerless.

## Keycloak service-account configuration

Give each gateway a confidential client with service accounts enabled. Assign
only its required client scopes, arrange for the access-token `aud` claim to
include the website API audience, and include the assigned scopes in the
access token. Use a dedicated audience mapper for the API. The gateway uses
HTTP Basic client authentication to obtain tokens with the client credentials
grant. [Keycloak server administration guide](https://www.keycloak.org/docs/26.8.0/server_admin/#_service_accounts)

| Permission | Scope |
| --- | --- |
| Davis live and archive weather ingest | `ingest:weather` |
| EG4 and Victron SmartShunt ingest | `ingest:power` |
| JK BMS ingest | `ingest:bms` |
| Home Assistant exporter | `ingest:power` and/or `ingest:weather` for the configured contracts |
| Image ingest | `ingest:images` |
| Protected reads | `read:power` or `read:weather`. `read:api` satisfies both. |

For SmartShunt, reserved home-energy sources and Home Assistant exporter
sources, add an issuer-controlled `source` access-token claim with each exact
source ID. Keep issuer-side claim assignment under administrative control.
For migration of a source already reserved by an active static key, bind the
gateway service account's `sub` to that key's database ID. For example, use a
local `deploy/hvo-docker/docker-compose.override.yml` with this service
environment mapping. The [website rollout helper](../../deploy/hvo-docker/README.md#authorized-rollout-and-rollback)
includes that file automatically, including when an image tag is selected.

```yaml
services:
  hvo-website:
    environment:
      ApiBearer__LegacySourceOwners__1c0463fc-90f2-4354-ac8a-890a195cf2e1: "d34eaa97-455d-43c0-bbd1-fb7a11b40a38"
```

The key is the service account's subject and the value is the legacy
`v9.ApiKey.Id`. The binding requires an exact `source` grant for each source
in the request. It leaves the existing key usable for rollback, and a separate
active key's conflicting reservation still denies the write. See
[ingest ownership](ingest-trust-boundaries.md).

## Gateway configuration

Set `Edge:IngestAuth` in the mounted `gateway.json` and restart through the
approved deployment workflow. `ApiKey` is the default. With `ClientCredentials`,
mount the OAuth client secret as a readable regular file in
`Edge:Paths:SecretsDirectory` (normally `/run/secrets`) and specify only its
filename. Keep credential values in secret files.

```json
{
  "Edge": {
    "IngestAuth": {
      "Mode": "ClientCredentials",
      "TokenEndpoint": "https://keycloak.example.invalid/realms/observatory/protocol/openid-connect/token",
      "ClientId": "observatory-smartshunt",
      "ClientSecretFile": "keycloak-client-secret",
      "Scopes": ["ingest:power"],
      "TimeoutSeconds": 10
    }
  }
}
```

Use HTTPS for the token endpoint and central ingest. Disposable tests can
enable `Edge:IngestAuth:AllowInsecureTokenEndpoint` to allow HTTP loopback on
both the token endpoint and the central ingest endpoint. The gateway's existing
`AllowInsecureCentralIngest` switch is also required for HTTP loopback ingest.
ClientCredentials startup rejects non-loopback HTTP on either endpoint.
The selected credential is loaded at startup. Restart the gateway after replacing
its credential file. `TimeoutSeconds` bounds
token HTTP operations (1–60 seconds). Optional `Audience` and `Resource` send
the corresponding form parameters when the provider supports them. For a
standard Keycloak client, use the audience mapper and leave those parameters
unset.

The gateway caches tokens and refreshes them before expiry. On an ingest 401
it refreshes and retries the same request once. The protected
`/diagnostics/status` response includes `ingestAuth.mode`,
`ingestAuth.tokenState` and `ingestAuth.lastErrorCategory`. Its diagnostics key
is separate from the outbound credential. To roll back the outbound path,
select `ApiKey` with the previous central API key filename and endpoint.
