# Ingest ownership and proxy trust

Every source-bearing POST uses the same source-authority check before persistence. A batch with any unauthorized valid source is denied in full. It checks the authenticated credential's `source` claims. The CloudEvents envelope adds no source authority. `scope` claims remain required independently.

| Write shape | Identity checked |
|---|---|
| Power readings, raw JSON or CloudEvents batch | Every payload `SourceId` and `SourceSystem` |
| Power device inventory, configuration, energy, gateway status | Snapshot `SourceId` and `SourceSystem` |
| Power inverter/MPPT detail, single and batch | Every snapshot `SourceId` and `SourceSystem` |
| SmartShunt observations batch | Each matched summary/detail source; exact owner required |
| Weather raw single, raw JSON or CloudEvents batch | Every `StationId` and `SourceSystem` |
| Davis weather archive batch | Every `StationId`; fixed Davis source system |

The HTTP regression matrix discovers these POST actions, so an added route requires an explicit policy/test decision. BMS writes carry `DeviceAddress`, not `SourceId`/`StationId`; their existing device/scope contract is preserved.

Source IDs are trimmed consistently for authorization and persistence; SmartShunt's existing payload validation instead requires an already-trimmed ID. `kasa:` and `govee:` prefixes (including case aliases), and `homeassistant-*` source systems, require an exact ordinal `source` claim. SmartShunt always requires that exact claim, even for otherwise unreserved sources. An active, unexpired claim on another key reserves a source across every write shape. SQL-side comparisons retain database collation equivalences and check trimmed/case aliases; these aliases never grant exact ownership. Unreserved legacy sources remain writable with the existing ingest scope. Multiple active keys claiming equivalent IDs cause conservative denial rather than allowing one claimant to overwrite another. Provision unique source owners and use the exact spelling from their claims.

For a gateway transitioning to Keycloak, a server-configured subject binding
lets a JWT use its own gateway's existing static key reservation. Every source
in the request must match the token's issuer-controlled source grants exactly.
Other active keys still reserve their sources. [Phase 2 service account
configuration](keycloak-m2m.md)

Both credential expiry and source reservation use the injected `TimeProvider`. UTC `ExpiresAt` is an inclusive hard boundary: at expiry the credential is rejected and its reservation is no longer active. Authentication caches are clipped to that boundary; nonexpiring positive credentials recheck within five minutes, and negative lookups within thirty seconds. Revocation and changes to cached key claims retain that bounded five-minute delay; absolute credential expiry does not.

## Forwarded headers

Enable forwarding with `ForwardedHeaders:Enabled=true` or the existing host switch `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`. Configure the immediate trusted peer explicitly when it is not loopback:

```json
{
  "ForwardedHeaders": {
    "Enabled": true,
    "KnownProxies": [ "192.0.2.10" ],
    "KnownNetworks": [ "198.51.100.0/24" ]
  }
}
```

These documentation addresses are examples, not a description of production. Environment equivalents include `ForwardedHeaders__KnownProxies__0` and `ForwardedHeaders__KnownNetworks__0`. Proxies are IP literals; networks are canonical CIDRs. Malformed addresses/networks, unspecified proxy addresses, and `/0` networks fail startup. When neither list is supplied, trust is limited to IPv4 loopback `127.0.0.0/8` and IPv6 loopback `::1`. Explicit lists replace those defaults. Both lists cannot jointly express an unrestricted/empty trust policy.

Final options restore these limits even when the framework's host switch initially clears trust lists. When its normalized `ForwardedHeaders_Enabled` host key is true, the [framework startup filter](https://github.com/dotnet/aspnetcore/blob/v10.0.11/src/DefaultBuilder/src/ForwardedHeadersStartupFilter.cs) installs the single forwarding middleware; the application adds forwarding only when that filter is inactive and the application opt-in is enabled. Both opt-ins together, and the real ASPNETCORE environment opt-in alone, therefore process forwarding exactly once. Both supported switches retain their existing enablement behavior; neither is cleared or rewritten. Processing accepts only the nearest hop (`ForwardLimit=1`), including IPv4-mapped IPv6 peers in configured IPv4 networks. There is no separate manual `X-Forwarded-Proto` scheme override. Unknown peers cannot alter scheme or client IP through these headers. Missing or malformed forwarding retains the framework's bounded behavior; operators must make the immediate trusted proxy overwrite untrusted incoming headers.

Before rollout, determine the immediate peer or network and configure the smallest applicable trust range. Remote TLS termination requires explicitly trusting a non-loopback peer. For browser authentication, the trusted proxy supplies `X-Forwarded-Proto` and `X-Forwarded-Host`. Use `ForwardedHeaders:AllowedHosts` to constrain accepted forwarded hostnames. Verify that the proxy produces the registered external HTTPS URLs for Keycloak's `/signin-oidc` and `/signout-callback-oidc` callbacks. Local host tests use test-owned OIDC metadata.

The fast route matrix uses EF InMemory to verify authorization and absence of writes. The SqlServerIntegration lane also exercises the same discovered route inventory and payloads through the actual HTTP/authentication pipeline against #409's disposable, migrated SQL Server fixture. It verifies no telemetry persistence for denied single/batch/archive/snapshot writes, authorized owner and legacy persistence, mixed CloudEvents batches, trimmed/case/accent-equivalent reservations, conflicting active owners and inclusive UTC expiry. Separate SQL application instances compare primed and empty authentication caches at hard expiry. Collation variations affect only a test-owned database column; no application schema or production collation is changed. Run this lane with `bash tools/run-sql-server-integration-tests.sh` after the pinned solution build.
