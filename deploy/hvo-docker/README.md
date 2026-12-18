# Self-hosted website deployment

This is the current checked-in website deployment entry point. The website
serves the dashboard and central ingest API on `hvo-docker`; Pi collectors post
to its internal API. Read [publishing](../../docs/CONTAINER_PUBLISHING.md),
[Data Protection](../../docs/WEBSITE_DATA_PROTECTION.md) and
[infrastructure/recovery ownership](../../docs/SHARED_INFRASTRUCTURE.md) before an
authorized rollout. No deployment is implied by repository validation.

## Davis collector migration

The separately managed Davis Compose project runs beside the website under
[#462](https://github.com/HualapaiValley/HVO.WebSite/issues/462).
Its [placement and migration notes](davis/README.md) retain the existing Davis
Compose file, mounted secrets and durable outbox contract. Runtime uses its
MTU 1450 bridge and existing amd64 image. Roy's final acceptance requires 15
minutes of healthy collection/ingest before disabling restart of the stopped
Pi; CWOP/WU/MQTT errors are recorded for diagnosis and do not trigger rollback.
The historical host-network build overlay has been removed. Obtain new Davis
images through [CI publishing](../../docs/CONTAINER_PUBLISHING.md#davis-ci-publishing)
and the [registry-pull handoff](../pi-gateways/davis/README.md). Never build on
hvo-docker or home-docker, including when an image is missing. Kepler/Roy owns
the registry-image cutover; never restart the preserved Pi alongside this collector.

## Prerequisites and configuration

- Docker CLI/Compose, the authorized `hvo-docker` SSH context and target access.
- Existing external networks `website_default` and `mssql_default`. Compose
  does not create them. The website currently resolves SQL as `mssql`; moving
  to the shared-stack candidate's `hvo-infrastructure` requires a separate
  reviewed connectivity/data migration.
- Reachable SQL Server/database and the intended connection string. Startup
  seeding runs EF migrations; authorize and checkpoint that actual target before
  starting a replacement. Schema authority is `HVO.DataModels`; an env template
  is not permission to migrate production data.
- For Keycloak, use the `hvo-website` confidential client in the `hvo` realm.
  Register `https://www.hualapaivalleyobservatory.org/signin-oidc` and
  `https://www.hualapaivalleyobservatory.org/signout-callback-oidc` for login
  and post-logout respectively. Caddy must be a trusted forwarded-header peer
  and pass the external HTTPS scheme and host. Replace the documentation-only
  `192.0.2.10` in `ForwardedHeaders__KnownProxies__0` with the exact immediate
  Caddy source address seen by the website. If that address varies, leave the
  proxy setting blank and set `ForwardedHeaders__KnownNetworks__0` to the
  smallest CIDR containing the required Caddy addresses. When both settings
  are blank, only loopback peers are trusted. The Compose host allowlist
  defaults to `www.hualapaivalleyobservatory.org`.
- At approved cutover, the secret custodian materializes the Keycloak client
  secret at `HVO_WEBSITE_OIDC_SECRET_PATH`. Compose bind-mounts it read-only as
  `/run/secrets/hvo_website_oidc_client_secret`. The website fails startup if it
  cannot read a non-blank regular file. Keep its contents out of `.env`.
- Dedicated website runtime identity with secret-read access to `hvo-central-kv`
  when `KeyVault__Uri` is populated, and wrap/unwrap access to the configured
  Data Protection key independently of the startup secrets provider.
- Durable `hvo-website-data-protection` volume, restricted checkpoint and a
  recovery owner. Preserve `DataProtection__ApplicationName=HVO.WebSite.v9`
  and access to every older protector still needed by retained keys.
- A reviewed registry image pulled onto the target Docker daemon. Publishing a
  registry tag does not prove target availability; do not build on hvo-docker
  or home-docker.

From the repository root, initialize only on **first install**. Existing files,
including symlinks, stop this sequence; do not overwrite an operator's settings:

```bash
set -euo pipefail
test ! -e deploy/hvo-docker/.env && test ! -L deploy/hvo-docker/.env
(umask 077; set -o noclobber; cat deploy/hvo-docker/.env.example > deploy/hvo-docker/.env)
chmod 600 deploy/hvo-docker/.env
```

Review non-secret host/database/image values in the ignored file. Before the
global sync helper below, establish the
[existing root bootstrap, sourced SSH field, parsable root/website SQL strings
and whole-helper vault/materialization scope](../../docs/development/key-vault-materialization.md).
Creating this website file alone is insufficient, and `--apply` does not create
a complete root bootstrap. Then, with the approved prerequisites satisfied:

```bash
./scripts/sync-secrets-from-keyvault.sh --check
# Local file changes only after reviewing drift:
./scripts/sync-secrets-from-keyvault.sh --apply
```

Synchronization populates `AZURE_CLIENT_*` from `WebsiteRuntime--*`, distinct
from the developer identity. To disable startup secrets loading, set the
single assignment `KeyVault__Uri=` in the deployed env file and in any handoff
copy that will replace it. Check and apply preserve this explicit blank.
A missing or nonempty assignment continues to synchronize to the central vault
URI. The helper still materializes credentials and Data Protection still needs
its wrapping-key access. Synchronization leaves vault credentials in place. Managed
website files must already exist; custom `HVO_WEBSITE_ENV_FILE` (or legacy
`HVO_WEBSITE_DEPLOY_ENV_FILE`) locations need explicit secure materialization.
Never dump the env file, rendered Compose environment or key-ring XML.

## Safe configuration checks

Phase 2 API bearer authentication is opt-in. Set `ApiBearer__Enabled=true`,
`ApiBearer__Authority` to the exact realm issuer, and `ApiBearer__ValidAudience`
to the dedicated API audience. The website obtains signing keys through
discovery and JWKS. Existing `X-Api-Key` clients continue to work. The browser
client and secret file remain configured through `Oidc__*`. See the [service-account
scopes and transitional source bindings](../../docs/development/keycloak-m2m.md).

Shell environment overrides `--env-file` during Compose interpolation. Remove
unintended exports; the deploy helper warns about them. `config --quiet` proves
syntax/interpolation validity, not the expected effective values. Inspect only
non-secret facts with an assertion that emits no rendered values:

```bash
set -euo pipefail
docker compose --env-file deploy/hvo-docker/.env \
  -f deploy/hvo-docker/docker-compose.yml config --quiet
docker compose --env-file deploy/hvo-docker/.env \
  -f deploy/hvo-docker/docker-compose.yml config --format json |
  jq -e '.services["hvo-website"] as $s |
    $s.environment.ASPNETCORE_URLS == "http://+:8080" and
    ($s.environment.ForwardedHeaders__KnownProxies__0 != "" or
     $s.environment.ForwardedHeaders__KnownNetworks__0 != "") and
    $s.environment.ForwardedHeaders__KnownProxies__0 != "192.0.2.10" and
    $s.environment.DataProtection__ApplicationName == "HVO.WebSite.v9" and
    $s.environment.DataProtection__KeysDirectory == "/root/.aspnet/DataProtection-Keys" and
    $s.environment.DataProtection__BlobUri == "" and
    any($s.volumes[]; .type == "volume" and .source == "hvo-website-data-protection" and
      .target == "/root/.aspnet/DataProtection-Keys") and
    .networks.website.name == "website_default" and .networks.mssql.name == "mssql_default"' >/dev/null
```

These local render checks do not contact a production Docker daemon, verify SQL
or attest live identity/key access. Do not redirect the full JSON into logs or
artifacts: it contains secrets.

## Authorized rollout and rollback

The checked-in [Compose](docker-compose.yml) listens on HTTP 8080, published as
host port 80, behind the host's separately managed TLS/proxy boundary. Its probe
is `/health/live`; assess `/health/ready` and actual central ingest separately.
The image contains no baked TLS certificate. If local HTTPS is required, mount
the certificate at runtime with secret-backed Kestrel settings.

After the configuration/identity/data/key-ring prerequisites and approved
checkpoint are satisfied, select an image that is already present on the target:

```bash
./scripts/deploy-hvo-website.sh --dry-run --context hvo-docker --tag <tested-image-tag> --no-build
# Recreates the website, waits, and verifies container/key-ring policy:
./scripts/deploy-hvo-website.sh --context hvo-docker --tag <tested-image-tag> --no-build
./tools/verify-website-data-protection.sh hvo-docker
```

The helper automatically layers a local `deploy/hvo-docker/docker-compose.override.yml`
over the base Compose file when present. Use its `services.hvo-website.environment`
mapping for [legacy source bindings](../../docs/development/keycloak-m2m.md#keycloak-service-account-configuration)
and indexed API audiences. The file stays local and the helper applies the
generated `--tag` image override last.

`--tag` sets an image override and removes the build definition; the script
does not explicitly pull that tag. Without `--tag`, it builds unless `--no-build`
is selected. The base Compose has a build definition but no explicit image
tag, so `--no-build` alone is not a registry-tag selector. An approved pull, if
needed, must target the same daemon before rollout.

Verify readiness, fresh Keycloak sign-in, role enforcement, logout and bounded
ingest after rollout. A rollback to an image that expects `EntraObjectId`
requires the reverse EF migration before that image starts. Preserve the
key ring and verify the database checkpoint before reversing the schema.
The [Data Protection runbook](../../docs/WEBSITE_DATA_PROTECTION.md)
governs first plaintext-ring migration and restricted rollback archives. Never
use `down -v` or broad volume pruning. The
[former ACA record](../../docs/archive/website-container-app.md) preserves its
identity/blob/wrapping-key evidence separately.

## Other host stacks

[shared-infrastructure/compose.yaml](shared-infrastructure/compose.yaml) and
[observability/compose.yaml](observability/compose.yaml) are separately owned
deployment candidates; do not launch them beside existing services on the same
ports or with empty replacement stores. Follow the dated-state qualifications,
storage guards, application-aware migration and recovery gaps in
[shared infrastructure](../../docs/SHARED_INFRASTRUCTURE.md).
