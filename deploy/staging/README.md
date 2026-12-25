# Manual Fitness App staging on Dev

Phase 4 provides repository implementation only. No Docker permission, host,
certificate, firewall or container changes are activated by these files. Production,
GHCR publishing and Cloudflare remain Phase 5 design only.

## Access and approval

The owner requests **full Docker access for Codex on Dev**, accepts that it is
root-equivalent, and does not want a separate broker. The script runs directly as
`codex` (UID/GID 1001), never as root or through sudo. Docker-group membership and
execution-environment socket access still require separately reviewed administrator
changes. An administrator can perform the one-time setup; do not change permissions
or weaken security controls silently. No installer or privilege-changing command
is run by the staging tooling.

An explicit owner request to deploy to Dev staging authorizes one transaction.
It covers the build, verified backup, migration, restart, readiness check,
rollback on failure and existing retention after success. Tell the owner the
resolved commit and staging target and proceed on that request. Separate Docker
mutations such as a standalone restore or cache deletion require their own
authorization. Read-only planning, status and logs need no confirmation.
Repository implementation approval alone does not authorize a deployment.

For deployment, `plan` prints the plan as JSON to stdout and its exact fingerprint
to stderr. Pass that fingerprint to `deploy --plan-fingerprint` to execute the
authorized plan in one invocation. A changed plan is refused before mutation.
Replan and continue if the original request still covers the new plan. Ask the
owner if the operation or scope needs to change. Deploy also accepts the existing
interactive confirmation, which remains required for other mutating commands.
These are operator checks against accidental changes. They do not enforce
authorization against a user with full Docker access. Run required execution
approvals through the host's approval mechanism.

## Strict staging and production separation

- Only a clean, committed, checked-out `feature/*` branch may deploy to staging.
  For latest main, fetch `origin/main` and select a local staging feature branch
  at that exact commit. Main itself, detached HEAD, dirty source and remote
  Docker/Compose target overrides are rejected. No push/commit watcher or
  automatic deployment exists.
- Target is the local Dev host `dev` with assigned address `192.168.1.193`, fixed
  socket `unix:///var/run/docker.sock`, project `fitness-app-staging`, and fixed
  user-private paths. Docker environment overrides/proxies are discarded; an
  isolated staging client-config path avoids implicit production contexts.
- Apps VM and production secrets/credentials are absent from this tooling. The
  checks prevent accidental targeting, not deliberate bypass by a privileged user.
- Never merge feature branches into main on Dev or bypass GitHub PR review and
  human approval. The existing dedicated clean main checkout may continue its
  enabled fast-forward synchronization to already-approved `origin/main`; leave
  that host timer/configuration unchanged. Staging scripts never update main.

## Storage and runtime

The fixed host root is `/home/codex/.local/share/fitness-app-staging`, outside Git.
Its `data`, `keys`, `config`, `backups`, `releases` and `failed` directories are
owned by codex and private (0700). State, journals, manifests and secret snapshots
are private (0600). Existing ancestors must not redirect through symlinks or allow
other users to write. These directories/configuration are provisioned only during
separately approved commissioning; the scripts refuse unsafe/missing storage.

One non-root application container hosts the API and Blazor WebAssembly client.
SQLite needs no database service. Compose explicitly uses UID/GID **1001:1001**,
matching codex so private bind mounts and paired backup/restore need no root helper.
The image's default non-root UID remains 1654 for other explicitly configured uses;
never run staging as root. Data is mounted at `/var/lib/fitness-staging/data`, and
keys at `/var/lib/fitness-staging/keys`; neither is in public assets/build context.

An approved deploy provisions a separate private `logs` directory and mounts it
at `/var/lib/fitness-staging/logs`. It holds the bounded application log spool
outside the paired database/key backups. Restoring a monitored release can
create a missing private spool; the backup does not restore log history. See
the [private monitoring setup](../../monitoring/README.md#private-dashboard-on-dev-staging)
for dashboard access and independent operation. Older releases keep their saved
Compose configuration and can start or restore without the mount.

`config/settings.json` contains a separate staging signing key and certificate
password; use `settings.example.json` as an invalid-placeholder template and replace
values privately. `config/server.pfx` contains only the server certificate/private
key, not the CA private key. Each release retains a mode-0600 configuration/PFX
snapshot for recovery. Plans contain fingerprints and paths, never secret values.
Secrets are not Docker environment variables, command arguments or Git files.
Do not print configuration, passwords, account data or reset links into chat/logs.

Resource limits are 2 CPUs, 896 MiB RAM, 128 PIDs, a read-only root filesystem,
dropped capabilities, no-new-privileges, 32 MiB temporary storage, and three 10 MiB
Docker logs. Danish diary dictation can use both CPUs and has headroom for the
model and ASP.NET Core during inference. SDK builds, image caches, database/mail
and backups use host storage. Deploy checks for at least 2 GiB free under the
state root and 512 MiB in temporary storage before building. It rechecks the
state root's 2 GiB minimum after the build and before stopping the existing
container. Assess actual image/backup size and Dev's available RAM before approval.
Successful approved deployments and backups apply the retention policy below.

## Commands through Codex

From the selected feature checkout containing the reviewed tooling:

```bash
python3 scripts/staging.py plan --branch feature/example
python3 scripts/staging.py deploy --branch feature/example --plan-fingerprint FINGERPRINT
python3 scripts/staging.py status
python3 scripts/staging.py logs
python3 scripts/staging.py plan --operation stop
python3 scripts/staging.py stop
python3 scripts/staging.py start
python3 scripts/staging.py restart
python3 scripts/staging.py backup
python3 scripts/staging.py plan --operation cleanup
python3 scripts/staging.py cleanup
python3 scripts/staging.py plan --operation recover --backup BACKUP_ID
python3 scripts/staging.py recover --backup BACKUP_ID
```

`plan`, `status` and bounded `logs` are read-only. Deployment plans need committed
source and provisioned config. Review the entire transaction: build, quiesce,
paired backup, explicit migrations, recreate, health checks and recovery if needed.
The plan names the fixed container/network, proposed image, storage and exact
commit. The deploy command reports progress through the build and update, plus
the elapsed times for the image build and app readiness.
The selected feature must include staging command/settings support; older branches
are rejected. Reviewed deployment tooling and its fingerprints are part of the
plan alongside the exact source archive/commit. The built immutable image ID is
recorded; a mutable tag alone is not the deployed artifact identity.

## Lifecycle, health and recovery

`unless-stopped` keeps active staging running across application crashes and Docker/
VM restarts; deliberate stop stays stopped after reboot. `stop` retains the
container, database, keys and configuration. `start` reuses the recorded container.
Deploy explicitly activates the selected feature version. No boot timer recreates
stopped staging and no command resets data or deletes volumes. See
[Docker restart policies](https://docs.docker.com/engine/containers/start-containers-automatically/).

Staging-only live/ready checks return constant responses without private details.
Readiness requires database access and no pending migrations. The container's HTTP
health listener is bound only to its loopback and is not published. Docker health
alone does not restart a still-running unhealthy process; deployment waits for
readiness and stops a failing candidate.

Operations serialize under a host lock. Deploy builds before stopping the old
application, then stops writers and verifies a paired backup of all database/WAL
files plus the complete Data Protection key ring. Its manifest records hashes,
previous image/branch/commit/config and running/stopped state. Backup failure
prevents migration. A one-shot command in the candidate image applies migrations
without starting HTTP or notification workers; ordinary Staging startup never
applies migrations implicitly.

Failure stops the candidate, preserves failed data/keys, restores the matching
backup pair, and recreates the previous immutable image/config. Never assume an
old image can safely use a newly migrated database. Previously stopped staging
remains stopped. Empty first-deploy recovery restores empty storage and removes
only that failed staging container. Approval for this transaction must include
these possible recovery actions; unrelated deletion is never authorized implicitly.

`pending.json` records interrupted deployments. `restoring.json` protects paired
restore until compatible container recreation/removal and required readiness both
succeed. Start/restart/deploy remain blocked while recovery is unresolved. Approve
`recover` again with the **same recorded backup ID** after an interrupted restore,
even if a live data/key directory is temporarily absent. Replacements are verified
and resumed safely; failed state is preserved. If a previous readiness attempt
wrote data, it is preserved as another failed snapshot before restoring the approved
pair again. Do not remove journals, substitute a different backup or create empty
missing directories. A pending update without a complete backup requires explicit
operator inspection rather than automatic reset.

Retention runs only after successful approved deploy/backup operations; it never
starts staging or runs on a host timer. The operation approval includes this policy.
Keep the five newest complete, hash-verified database/key backups and the newest
failed-state snapshot. Preserve the live database/keys, current release, and every
image/configuration referenced by retained backups or any existing container.
Delete only unreferenced staging release directories and unused exact
`fitness-app-staging:<commit>` tags and unused dangling images carrying the
explicit `com.fitness-app.staging=true` ownership label (added to new builds). Pending deployment/import/recovery journals,
unknown entries or corrupt backups block cleanup for operator inspection. Cleanup
failure is reported without rolling back a healthy deployment. `cleanup` previews
and confirms its exact targets under the same operation lock. No force removal,
global image/volume prune, or automatic deletion of incoming transfers occurs.
Docker build cache and unrelated images are outside this retention policy.

Backups are local, not disaster recovery. Define an encrypted off-host copy separately. Real SQLite/encrypted-diary restoration, permissions,
reboot behavior and container networking require an approved commissioning exercise;
synthetic transaction tests do not establish those runtime results.

## Private HTTPS and safe external effects

Only `192.168.1.193:8443` is published. Use `https://192.168.1.193:8443` over LAN or
the existing Tailscale gateway host route. Review Docker/firewall/router behavior
before activation; no public forwarding, Cloudflare or Tailscale installation is
performed by this phase.

Separately approve a dedicated private staging CA and a server certificate with IP
SAN `192.168.1.193`, server-auth usage and sensible expiry. Keep the CA private key
offline and outside application mounts. Place only the password-protected server
PFX in private config. No CA creation, key copying, trust installation or DNS/
firewall changes are performed by repository implementation.

Install only the CA certificate through the owner's trusted channel. Trust it for
SSL in Mac Keychain; on iPhone, install the profile and enable full trust under
Settings → General → About → Certificate Trust Settings. Follow
[Apple's certificate trust instructions](https://support.apple.com/en-us/102390).
Never bypass TLS warnings, use `curl -k` or reuse a localhost development certificate.
Verify Safari login/refresh/cookies and LAN/Tailscale access on both actual devices
before claiming HTTPS works there. Renewal/trust removal remains an operator task.

Email defaults to private pickup files under persistent `data/mail`, which may
contain reset links and must never be published. External SMTP is forcibly
replaced with Pickup unless `Staging:AllowExternalEmail` is explicitly true. Push
configuration is cleared unless `Staging:AllowWebPush` is explicitly true. Controlled
external tests also need valid staging credentials and explicit owner approval for
delivery. Owner-authorized account imports must retain staging external-effect controls; never enable imported live push subscriptions implicitly. Production defaults
are not silently changed.

## Verification and Phase 5

Checks: `./scripts/verify.sh verify`,
`./scripts/verify.sh publish`,
`node --test tests/FitnessApp.IntegrationTests/*.test.cjs`, and
`python3 -m unittest discover -s tests -p staging_test.py` (included in Verify).
No Docker invocation is needed by these tests. Actual Docker build/Compose, mount
permissions, migration/restore, crash/reboot, private exposure and device trust
checks require separately approved commissioning.

The Publish check exercises the actual published HTML, bootstrap, runtime modules
and Wasm assets through an isolated synthetic published host. It catches a working
API/HTML shell with a broken client bootstrap; it is not a browser-render assertion.
After an approved deployment, also verify that the login page actually renders in
a fresh browser context and that bootstrap/runtime requests have no failures.

Future production: feature → PR → human review and required tests → approved
GitHub merge into main → GitHub Actions verification → GHCR immutable commit/digest
image → Apps VM101 health-verified deployment. Only main provenance is eligible.
Use protected environments, least-privilege registry/deployment credentials,
separate database/keys/config/secrets and paired recovery. Cloudflare is a later
access decision. No production workflow, registry publishing or production
credential is created in Phase 4.
