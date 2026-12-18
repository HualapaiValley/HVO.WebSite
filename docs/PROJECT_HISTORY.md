# Project history

Decision-oriented context; release notes belong in the [root changelog](../CHANGELOG.md). Keep entries short, dated and source-backed. Complete prior sessions, including hardware measurements, private-GATT research and June model experiments, are preserved in the [source archive](archive/2026-10-04-project-history-source.md); observation dates not recorded there remain unknown.

## 2026-12-18 — Website Phase 2 Keycloak authentication

[#513](https://github.com/HualapaiValley/HVO.WebSite/issues/513) adds opt-in
Keycloak access-token validation to the website API and a shared
client-credentials HTTP handler to the five gateway outboxes. Static keys
continue to work during migration, and existing linked owners are enabled
by default. Transitional subject bindings preserve source reservations during
per-gateway cutover. The website rollout helper layers local source bindings
over the base Compose file, and the Pi helper validates the selected ingest
credential before sync. ARM64 and isolated Keycloak rehearsal precede deployment.
See the [Phase 2 configuration](development/keycloak-m2m.md).

## 2026-12-17 — Website Phase 1 Keycloak authentication

[#510](https://github.com/HualapaiValley/HVO.WebSite/issues/510) moves interactive
website sessions to the shared Keycloak realm and standard ASP.NET Core OIDC
and cookies. The host supplies a read-only client-secret file independently of
legacy Key Vault configuration. Collector API keys and scope policies keep their
existing contract. The reversible API-key owner migration preserves stored
identifiers as `SubjectId`. Native ARM64 qualification, isolated Keycloak
rehearsal and production cutover are separate steps.
Compose takes the immediate Caddy peer or a narrow CIDR from the operator for
HTTPS callback generation. Secret synchronization preserves an explicit
startup Key Vault opt-out in the website env files.

## 2026-11-16 — Manual review bootstrapping

Roy accepted (5:09 PM PST) the two round-2 independent reviews of 8c16c3bc — Sol
(requested model only (codex_cliproxy/gpt-6.1-sol xhigh); T3 reported no executed
model) and
Opus deep (requested claude_cliproxy/claude-opus-5-5 max; provider-reported
claude-opus-5-5, unauthenticated), both CLEAN — as a manual bootstrapping decision
for the High-risk review minimum. Family identity was not authenticated; this is
not authenticated proof of two families. The decision covers only disclosed family
uncertainty and waives no other requirement, including coverage, independence,
required checks, local evidence, the PR-ready stop or merge authorization. It does
not carry over to another head: each new head needs its own reviews and, if needed,
its own recorded decision with the same disclosure. Max's review of 8c16c3bc found the procedure-only
direction sound, did not reject it, and requested clarifications.

## 2026-11-16 — Pilot rescope

Roy rescoped the pilot to AGENTS.md, policy, profile and skills files only. The
offline journal/collector/review-policy tooling was parked unchanged at branch
`parking/website-policy-pilot-tooling-20261116` (2513350) and removed from the
pilot; it is not part of the policy and enforces nothing.

<a id="unified-policy-baseline"></a>

## 2026-11-16 — Unified engineering policy preparation

The [local pilot policy](development/policy/common.md) and
[WebSite adoption profile](development/policy/website.md) preserve existing product
and CI requirements while defining common review tiers, coordination and thin
harness adapters. This is preparation against main at
`add1adc273ab0b3413acdd2541f499c427125af1`, based on the owner-approved
HVO-policy-proposal.md version 1. No active PR, CI producer, protection setting or
host configuration changes are included. The first pilot stops at PR-ready; any first merge needs Roy’s separate
authorization after evidence inspection.

Read-only observations on 16 November 2026: main was the SHA above; protection
was disabled and the ruleset list was empty. The remote allowed squash, merge and
rebase methods. Open PRs #477–480 and #485 were untouched; #434, #437 and #452
retained Roy's claims. No low-risk unclaimed pilot issue was selected or created.
These observations are historical evidence and must be refreshed before use.

## 2026-11-12 — Prepare secret materialization before writes (#437 candidate)

The global Key Vault helper now validates the trusted root/SSH bootstrap and
selected existing SQL inputs, reads required secrets, and checks dotenv/YAML
representations before managed writes, including Compose interpolation and YAML
escape constraints. Selected symbolic links and special files are rejected.
Failed preparation exits nonzero in both
modes and preserves destinations. The [materialization contract](development/key-vault-materialization.md)
retains owner SQL targets, optional paths and manually rotated SSH input.
Subsequent I/O failures explicitly report possible partial updates without
claiming rollback or synchronization success. Offline stub regressions run in
the existing deployment-policy lane; no live materialization or deployment was
performed. Refs #437.

## 2026-10-29 — Remaining Pi collectors use CI registry images (#466 candidate)

JK BMS, SmartShunt and EG4 now follow the Davis per-collector semver workflows:
self-hosted AMD runners use Buildx/QEMU to publish linux/amd64 + linux/arm64,
then verify registry platforms and the immutable index digest. Their Pi Compose
files require version/digest pins and the deployment helper forces `--no-build`
for every active direct collector. The [publishing and rollback handoff](../deploy/pi-gateways/README.md#collector-registry-publishing-and-pins)
replaces the former Pi build path while retaining device access and durable
volumes. [#466](https://github.com/HualapaiValley/HVO.WebSite/issues/466) authorizes
draft delivery and prerelease publication qualification only; actual deployments,
restarts and stable releases remain outside this candidate's scope.

Roy's [added scope](https://github.com/HualapaiValley/HVO.WebSite/issues/466#issuecomment-6508970538)
extends configurable OTLP endpoint/protocol/service identity to all four direct
collectors, including Davis's shared hvo-docker/Pi definition. An opt-in mounted
non-secret runtime `.env` is read after JSON and creation-time environment,
allowing app-setting updates on an authorized restart without changing images.
The directory bind and staged file replacement preserve mount visibility and
restore previous config/secrets/env on activation failure. Docker-owned settings
still require recreation. The earlier prerelease source predates this loader;
adoption needs a later publication and separately authorized replacement.

The three `0.0.0-ci.466.1` publications passed at the pre-loader source
`f8c5acd0e6bd564a45c26977fba13f112f0b9468`:
[JK BMS](https://github.com/HualapaiValley/HVO.WebSite/actions/runs/40959423836),
[SmartShunt](https://github.com/HualapaiValley/HVO.WebSite/actions/runs/40959425058),
[EG4](https://github.com/HualapaiValley/HVO.WebSite/actions/runs/40959425617).
Each readback verified exactly linux/amd64 + linux/arm64 and the version tag's
index digest. #466 / its draft PR retains the complete immutable references;
these qualification images must not be described as containing later changes.

All four loader-containing `0.0.0-ci.466.2` images later passed CI and independent
registry readback at `4991e0286cfdc89347491c7388215182c525bca8`; the
[immutable digest record](https://github.com/HualapaiValley/HVO.WebSite/pull/467#issuecomment-6509540318)
verifies exactly linux/amd64 + linux/arm64. Their source predates Kepler's
subsequent review corrections: intentional runtime-file > environment > JSON
precedence is now explicit, the deployment OTLP default belongs only in
Compose/env examples, and credential-like runtime keys fail with a generic error.
Ignored Compose secret-directory paths stay compatible; secret-file references
remain in mounted JSON. These corrections do not move the published tags.

## 2026-10-29 — Davis registry publishing candidate (#464)

Added an explicit semver/tag CI publication path for `hvo-davis`, using the
organization's x64 website runners and QEMU for arm64 because WebSite has no
native ARM runner-group grant. Buildx publishes and reads back a two-platform
index; deployment Compose requires the version and immutable index digest.
The [registry handoff](../deploy/pi-gateways/davis/README.md) replaces target-host
build instructions, including #463's historical host-network overlay. The first
prerelease `0.0.0-ci.464.1` passed
[CI publication and registry readback](https://github.com/HualapaiValley/HVO.WebSite/actions/runs/40923542379)
at source `76bc0972e43187ba5bdaa7748e2dde192c95ea49`. The draft candidate does
not deploy or restart the Davis collector; target qualification remains open.
Kepler/Roy owns the cutover from #462's one-off image.

## 2026-10-29 — Davis acquisition moves to hvo-docker (#462)

Davis now uses its original standalone Compose project, mounted configuration/
secrets and durable outbox on hvo-docker. The owner repaired stale package-cache
hashes and Docker defaults; the retained amd64 image was built with the approved
build-only host-network workaround, then reused on an MTU 1450 runtime bridge.
Earlier WU/CWOP failures caused verified, record-preserving rollbacks under the
old rule. Roy's final authorization keeps acquisition off the Pi: only inability
to run/stay healthy, no LOOP for 10+ minutes or outright website-ingest failure
permit rollback. Optional CWOP/WU/MQTT faults are recorded for later diagnosis.
A fresh stopped/checksum-verified transfer and 15 minutes of healthy core
collection/ingest precede disabling restart on the preserved Pi. All databases,
old snapshots, images and volumes remain retained. The
[placement and rollback runbook](../deploy/hvo-docker/davis/README.md) records
this contract; [#462](https://github.com/HualapaiValley/HVO.WebSite/issues/462)
holds actual observation boundaries, final restart state and delivery errors.

## 2026-10-11 — Public weather history within 24 hours (#446)

Raw history, hourly summaries and highs/lows support anonymous reads with optional
UTC-normalized dates and a strict positive 24-hour window. Raw reads retain the array
response with bounded timestamp/ID paging. Hourly summaries calculate from collected
v9 observations on demand; highs/lows no longer requires the legacy stored procedure.
Missing sensor values remain unknown, and ingest authentication is preserved.
[Query and compatibility rules](development/public-weather-history.md) explain the
defaults, station selection, partial hours and remaining Davis rain-storage limitation.

## 2026-10-04 - Documentation ownership and preservation (#416 candidate)

Grouped navigation now names all active project owners. EF schema references follow actual singular entities/context/migrations; headless collector manuals distinguish implemented bounded commands from future control. Complete marked archives preserve protocol/session/model/deployment evidence before old planning pages become compatibility pointers. Staging remains production-used pending #372/SDK #82; HA exporter stays disabled and authority cutovers retain the #414 contract. This candidate does not perform deployment, hardware writes, migration application or missing DR drills. The [disposition ledger](archive/2026-10-04-documentation-dispositions.md) accounts for every original review path and later guide.

## 2026-10-04 — Unified agent guidance and current UI consumers (#417)

OpenCode review/correction skills now route to the canonical `.agents` lifecycle;
one preparation role uses shared risk/disproof/context and correction checklists.
Claude/Copilot adapters share that profile without a competing review format or
fixed-model claim. Project instructions follow headless mounted-config/secret-file
collectors and owned MSTest/browser fixtures. CSS governance retains token/font/
palette/layout and sandbox sign-off requirements for the actual website and
ThemeSandbox consumers. Adoption/failure history remains source-bound and separate
from current authority; no workflow gate, application behavior, live operation or
repository protection setting changes in this batch.

Current JK MQTT documentation explicitly retains its existing secret-gated
settings-password button/command, positive ACK and DeviceInfo password readback.
That bounded credential-write exception does not imply generic BMS control,
explicit settings-query support or new live hardware qualification.

## 2026-10-04 — Source-backed operations and recovery ownership (#415)

Current runbooks now follow shared endpoint/auth and per-sender retry behavior,
mounted config/secret files, guarded HA transport, hardware-free fixtures and
hosted selective CI. Added a self-hosted website deployment entry; preserved the
former ACA identity/blob/protector record as explicitly superseded history.
Recovery ownership distinguishes existing procedures from missing service drills,
including the unresolved August SQL disk identity. No deployment, live hardware,
credential rotation, schema or runtime policy change is part of this batch.

Correction review added the shared [root-bootstrap/materialization prerequisites](development/key-vault-materialization.md),
qualified gist preview versus credential checking and HA agent-backed backup
creation, and documented the existing SQL derivation error-propagation hazard.
The helper's runtime behavior remains a separate reviewed-change boundary.

## 2026-10-04 — Verified gateway rollback checkpoints (#414)

Replaced SmartShunt's active-volume tar and destructive restore recipe with a
shared quiescent full-volume backup contract. A usable checkpoint now requires a
durable, explicitly owned archive, checksum, SQLite integrity and isolated restore
proof. Rollback preserves the current volume and later observations, restoring an
incompatible older schema only into a separate recovery volume with explicit
reconciliation. Davis/JK historical cutover evidence is retained; future #352 HA
authority migration stays separate. See [backup and rollback](gateways/sqlite-backup-and-rollback.md).

## 2026-10-04 — Canonical v9 weather query boundary (#410)

Added a separate scoped, typed weather query service for new website features over
v9 Davis raw/archive observations. Queries require a station, explicit UTC ranges,
bounded continuation and freshness/no-data handling. Existing legacy weather APIs
and stored-procedure historical access remain unchanged; external production writers
and consumers remain an explicit operational inventory rather than an absence claim.
See [canonical weather queries](development/canonical-weather-queries.md).

## 2026-10-04 — Canonical retry durability and BMS event-time history (#400)

- Reconcile conflicts against committed identities and keep unresolved records retryable;
  clear failed EF state before reuse and preserve atomic child writes.
- Serialize BMS mutation on SQL device rows and rebuild paged event-time suffixes,
  preserving raw observations and stable unaffected intervals across delayed delivery.
- Coordinate snapshot content proof with #402 while retaining public contracts.
  [Behavior and compatibility](development/canonical-ingest-retries.md) describe the boundary.

## 2026-10-04 — Complete UTC power-history windows (#405)

- Select deterministic source/bucket representatives before loading detail JSON, retaining
  the full requested range instead of silently capping newest raw rows.
- Emit complete bounded UTC grids with explicit null outage gaps; preserve PV skew/subtotal,
  source/device isolation and battery-facing signs. Capture and retain both query boundaries.
- Restore stored UTC timestamp kinds, use the injected clock and existing visible display
  zone policy. [Query and compatibility notes](development/power-history-utc.md) explain
  payload-work bounds, malformed-data fallback and timezone behavior.

## 2026-10-04 — Power snapshot observation identity (#402)

- Replaced historical source/content uniqueness with submitted source/time observation
  identity, retaining recurring states and fresh unchanged confirmations without rewriting
  old rows. Inventory/configuration remain producer-driven observed snapshots; no new
  periodic producer or confirmation timestamp is invented.
- Kept content proof for identical replay and rejected different content at an immutable
  identity. Latest/freshness queries retain source chronology and exclude impossible
  future/default timestamps. #400 owns matching uniqueness-race acknowledgement proof.
- Added the non-destructive index migration and actual SQL upgrade/downgrade coverage;
  [semantics and rollout guidance](development/power-observation-identity.md) documents
  per-type producer/reader evidence, storage growth and rollback limits.

## 2026-10-04 — Canonical SQL Server test boundary (#409)

- Added a disposable, owned SQL Server lane using the actual production EF registration,
  real clean/prior migrations, canonical queries, conflict and atomicity checks.
- Kept fast InMemory/SQLite tests and separated the provisioned SQL category from HA
  integration. Standard reviewed CI now requires the SQL lane and retains its report.
- Test-only databases/credentials/resources never use application connection settings.
  [Fixture guidance](development/sql-server-integration-tests.md) records tested upgrade
  checkpoints and reusable concurrency seams for #400/#402/#405/#410.

## 2026-10-04

### Interactive website foundation

- Established a Routes-owned interactive shell while retaining public/authenticated SSR and Entra policy handling. Dashboard reads begin after interactive render; shared layouts no longer retain anonymous navigation-event handlers.
- Added scoped typed dashboard operations and a cancellable, serialized refresh lifecycle. Current readings and history have independent cadences; current-time presentation and content/window history revisions continue updating without new row counts.
- Provider failures retain independently successful sections and expose retry; an interactive dashboard boundary contains unexpected rendering failures. Browser fixtures use the actual host with test-owned clock/providers/authentication, without production testing switches.
- #405 owns history projection refinements. Deployment, hardware and exporter enablement remain separately authorized work.

## 2026-10-03

### Shared Development Process Pilot

- Added the shared issue/epic/review/PR procedures and explicit AGENTS/Claude/Copilot routing while preserving project engineering guidance in `docs/AGENT_PROJECT_GUIDANCE.md`.
- Standardized actual author/reviewer/model/effort provenance, validation performers, independently verified finding threads, and the draft -> review -> gated CI lifecycle.
- Kept main/squash and operational authorization boundaries; archived the fixed #187–#198 campaign instructions as history. Adoption is tracked by #394; metadata automation becomes active once adopted on main.
- Excluded the archived `HVO.Database.sqlproj` from the active solution at the owner's direction. Preserved its SQL reference files and direct file-reading tests; EF Core migrations remain authoritative. The active build retains the zero-warning requirement.
- The owner adopted PR #395 and its first hosted main build/test and Docker smoke passed. Live controller qualification exposed GitHub's additional contents-write requirement for draft conversion; the follow-up scopes that capability to the trusted metadata job and requires a live token check. Independent follow-up review also identified that Actions run/job metadata associates target-event runs with the PR head; the controller now separates that association from trusted base admission and tested-merge binding, with realistic success/failure regression coverage. Candidate CI stays read-only; branch-protection enablement remained open pending qualification.

## 2026-08-18

### Home Assistant Core Setup Completion

- Closed the broad Home Assistant setup scope after validating Mosquitto, dedicated credentials, 15 Kasa parent integrations, managed YAML deployment, the reviewed ESPHome proxy definition and transport, and native H5074/H5075 `govee_ble` entities.
- Kept the HA telemetry exporter disabled with no production mappings or source claims.
- Moved permanent HVO Bluetooth proxy placement, temporary bridge retirement, HOME fallback-credential cleanup, and H5179 commissioning to focused follow-up issue #385.

### Direct Gateway Retirement Completion

- Archived the retired SolarAssistant outbox and data-protection volumes to `/home/roys/backups/hvo-issue-330` on `devPi5`.
- Verified both archives by SHA-256 and tar listing before deleting only the two explicitly named SolarAssistant Docker volumes.
- Confirmed Davis, JK BMS, EG4, and SmartShunt remained healthy and retained all active outbox and data-protection volumes.

## 2026-08-14

### Direct Gateway Retirement

- Retired the direct SolarAssistant and TP-Link/Kasa applications, tests, deployment definitions, containers, and images.
- Confirmed the active direct headless vNext collectors are Davis, JK BMS, EG4, and SmartShunt.
- Confirmed Home Assistant owns Kasa and Govee acquisition and presentation.
- Kept the implemented HA exporter intentionally disabled with no production mappings or source claims.

## 2026-05-24 - Collector ownership and BLE research

Kept Staging because real Davis code and tests consume the bridge; moved JK console
utilities to tools and retained Themes as active shared assets. Deferred and removed
the broker POC. Persistent per-device JK sessions/backoff and seven-device baseline
measurements informed isolation of mixed BLE workloads. Paired public SmartShunt
GATT became the collection baseline; private protocol and adapter experiments
remain historical evidence, not current enrichment or a new write permission.
The [complete session](archive/2026-10-04-project-history-source.md) retains exact
counts, captures, hardware/kernel identifiers, settings/history/private fields,
deployment observations and deferred questions; later append observation dates
are not inferred from this section heading.

## 2026-06-13 - Review experiments later superseded

Compared model prep outputs; removed a hanging token plugin and retained uncertainty
about exact token telemetry. June fixed-model, price and catalog statements are
[historical experiments](archive/2026-06-model-review-experiments.md). #417 adopted
canonical source-bound independent review using actual live capabilities; no old
ranking or prep role can approve its own implementation.

## Recovery evidence retained

Current [website data protection](WEBSITE_DATA_PROTECTION.md) owns persistent key
rings, HVO.WebSite.v9 application identity, encrypted wrapping-key version access
and rollback. [Former ACA/identity migration](archive/website-container-app.md)
retains old plaintext-restricted archive and hvoobs-kv protector evidence; old key
versions remain needed to unwrap old rings. Retired SolarAssistant archive paths
above remain recovery evidence. [Shared infrastructure](SHARED_INFRASTRUCTURE.md)
and [gateway operations](GATEWAY_OPERATIONS.md) distinguish written procedures
from missing service DR drills and the unresolved August SQL disk identity.

## 2026-10-04 — Ingest trust boundaries (#401)

Source authority now covers every source-bearing weather/power single, batch, archive and snapshot write through a shared check; unreserved legacy ingest remains supported and SmartShunt keeps exact ownership. Authentication cache entries carry hard UTC expiry and bounded deadlines using the injected clock. Forwarded header configuration validates explicit peers/networks at startup, preserves loopback defaults even with the framework host switch, and uses one trusted hop without a manual scheme override. Independent F1 review exposed duplicate framework/application forwarding: the application now defers to the active host startup filter so all switch combinations consume one hop, qualified by real-environment trusted multihop and OIDC regressions. The route discovery matrix and actual-host OIDC tests document the security boundary; deployment topology and Entra rollout verification remain operator work. See [ingest trust boundaries](development/ingest-trust-boundaries.md).

SQL-provider acceptance reuses the same route inventory and payloads against the disposable #409 fixture. It checks actual denied/authorized persistence, mixed batches, case/accent/trim aliases, competing reservations and hard UTC expiry with primed and empty authentication caches. SmartShunt's already-trimmed payload contract is preserved. Test collation changes remain confined to owned disposable databases.
