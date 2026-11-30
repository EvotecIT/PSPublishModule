# PowerForge.Web Linux Service Deployment

PowerForge provides generic package and deployment actions plus a root-owned promoter for small Linux systemd services. It complements server recovery: the actions deploy reproducible application code, while the recovery manifest captures host configuration, service units, certificates, encrypted secrets, and mutable state.

The service repository stays thin. It owns the service code, a validation script, and a secret-free package job. Choose either the protected-environment push deployment below or the host-initiated artifact pull. PowerForge owns packaging, artifact provenance, archive validation, atomic promotion, health checks, retention, and rollback.

## Runtime Contract

The service must:

- run from a stable `current` symlink under `SERVICE_ROOT`
- keep secrets and mutable state outside the release directory
- read `_powerforge/deployment.json` from the current release
- expose the deployed `sourceSha`, `workflowRunId`, and `workflowRunAttempt` through each configured health endpoint
- use a systemd unit whose restart is safe during deployment and rollback

The provenance health contract is enabled by default. Set `REQUIRE_HEALTH_PROVENANCE=0` only for a deliberate transitional deployment; a successful HTTP response alone does not prove which release is serving traffic.

## Host Setup

Install the promoter as root:

```bash
install -o root -g root -m 0755 \
  Deployment/Linux/powerforge-service-deploy.sh \
  /usr/local/sbin/powerforge-service-deploy
install -o root -g root -m 0755 \
  Deployment/Linux/powerforge-service-deploy-ssh.sh \
  /usr/local/sbin/powerforge-service-deploy-ssh
```

Create one root-owned configuration per service under `/etc/powerforge/services`:

```bash
install -d -o root -g root -m 0750 /etc/powerforge/services
install -d -o root -g root -m 0755 /srv/example/service
install -d -o example-service -g example-service -m 0750 /var/lib/example-service
install -d -o root -g root -m 0755 /var/lib/powerforge
install -d -o root -g root -m 0700 \
  /var/lib/powerforge/service-deployment-staging \
  /var/lib/powerforge/service-deployment-state
install -o root -g root -m 0640 \
  Deployment/Linux/powerforge-service.env.example \
  /etc/powerforge/services/example.env
```

`example-service` is the account configured by the systemd unit. Create that account
first or substitute the unit's existing `User=`/`Group=` values. `ReadWritePaths=`
opens the systemd mount namespace but does not bypass normal filesystem ownership and
mode checks.

Example configuration:

```dotenv
SERVICE_ROOT=/srv/example/service
SYSTEMD_SERVICE=example.service
SYSTEMD_READ_WRITE_PATHS="/var/lib/example-service"
LOCAL_HEALTH_URL=http://127.0.0.1:8080/healthz
PUBLIC_HEALTH_URLS="https://api.example.com/healthz https://api-alt.example.com/healthz"
REQUIRED_RELEASE_PATHS="package.json src/server.mjs"
RELEASES_TO_KEEP=5
REQUIRE_HEALTH_PROVENANCE=1
```

`SYSTEMD_READ_WRITE_PATHS` is optional. Set it to existing, space-separated absolute
data directories when the service unit uses `ProtectSystem=strict`. The root-owned
promoter writes a PowerForge-owned systemd drop-in and reloads systemd before restart,
so application releases remain immutable while declared databases, uploads, or other
mutable service state stay writable. The deployment rejects missing, relative, root,
traversal, symlinked, redirectable, release/control-plane-overlapping, or
systemd-special paths. Writable exceptions cannot contain or reside beneath the
service configuration, systemd configuration, lock, transaction, trusted staging,
or service/release roots.
Every parent must be root-owned and not group/world writable when the promoter runs
as root. Removing the setting removes only PowerForge's owned drop-in after a
successful deployment, while a failed deployment restores the previous permissions
before rolling the application back. Restoration preserves the previous drop-in owner,
group, and mode. If the permissions cannot be restored and reloaded, the promoter
keeps its recovery backup and stops instead of restarting with unverified access.
The systemd configuration root and unit drop-in directory must also be real,
root-owned, non-writable directory chains; the promoter never follows a service-owned
drop-in directory or reloads configuration from one. The same trust rule protects the
root-sourced service configuration and the canonical service/release roots. Deployments
are serialized by service id, systemd unit, and canonical service root. Cancellation
uses explicit non-zero signal exits, and rollback retains a rejected release whenever
the previous link or safe service state cannot be proven.
Immediately before switching `current`, the promoter persists the previous permission
and current-release state under `/var/lib/powerforge/service-deployment-state`, then
reloads the candidate policy. Transactions are keyed by the stable service id, so a
later invocation restores the recorded unit, service root, and systemd configuration
root even when current configuration was renamed or is temporarily unavailable. Before
validating a new service root, the promoter also scans pending transactions for another
service id that shares the configured unit or root and recovers that state under both
service locks. It proves the service restarted or stopped before accepting a new
deployment, so process termination or host loss cannot strand an uncommitted writable
policy. Restored drop-in and service-root filesystems are flushed before recovery state
is removed. Successful promotion retains a recognizable committed marker until the
transaction-directory rename is durable, then safely clears that marker on this or the
next invocation.

Give the dedicated deployment account only the exact promoter command it needs. Keep the service identifier fixed in sudoers rather than granting general root shell or `systemctl` access:

```sudoers
powerforge-example ALL=(root) NOPASSWD: /usr/local/sbin/powerforge-service-deploy --service example
```

Validate the effective sudoers rule with `visudo -cf` and `sudo -l -U powerforge-example` on the host.
The privileged command accepts no caller-controlled paths. It only reads
`/tmp/powerforge-service-example/artifact.tar` and `deployment.json`, then validates
their ownership and copies them into root-only staging before inspection.

Restrict the deployment public key to the streaming transport and the fixed services assigned to that
account. Repeat `--allow-service` only when one deployment identity intentionally owns several services:

```text
restrict,command="/usr/local/sbin/powerforge-service-deploy-ssh --allow-service example" ssh-ed25519 AAAA... deployment
```

The forced command rejects shells, forwarding, SCP/SFTP, unexpected archive entries, oversized payloads,
and service identifiers outside that key's allowlist. The composite deployment action streams exactly
`artifact.tar` and `deployment.json`; only the root-owned promoter crosses the privilege boundary.

## Caller Workflow

Pin both shared actions to the same exact PowerForge commit. Validation and packaging
run in a job with no protected environment. The deployment job downloads that exact
workflow artifact and owns the `production` environment so repository code never runs
in a process or job that can access deployment credentials:

```yaml
name: Deploy service

on:
  push:
    branches: [main]
    paths:
      - "Services/Example/**"
      - "deploy/linux/validate-service.sh"
      - ".github/workflows/deploy-service.yml"
  workflow_dispatch:

jobs:
  package:
    runs-on: ubuntu-latest
    permissions:
      contents: read
    steps:
      - uses: EvotecIT/PSPublishModule/.github/actions/powerforge-linux-service-package@POWERFORGE_COMMIT
        with:
          service-root: Services/Example
          service-validation-script: deploy/linux/validate-service.sh
          artifact-name: powerforge-service-example

  deploy:
    needs: package
    runs-on: ubuntu-latest
    environment:
      name: production
      url: https://api.example.com/healthz
    permissions:
      contents: read
    steps:
      - uses: EvotecIT/PSPublishModule/.github/actions/powerforge-linux-service-deploy@POWERFORGE_COMMIT
        with:
          artifact-name: powerforge-service-example
          deployment-service: example
          deployment-host: ${{ vars.POWERFORGE_SERVICE_DEPLOY_HOST }}
          deployment-port: ${{ vars.POWERFORGE_SERVICE_DEPLOY_PORT }}
          deployment-user: ${{ vars.POWERFORGE_SERVICE_DEPLOY_USER }}
          deployment-ssh-private-key: ${{ secrets.DEPLOYMENT_SSH_PRIVATE_KEY }}
          deployment-ssh-known-hosts: ${{ secrets.DEPLOYMENT_SSH_KNOWN_HOSTS }}
          source-repository: ${{ github.repository }}
          source-sha: ${{ github.sha }}

concurrency:
  group: powerforge-service-example
  cancel-in-progress: false
```

Store `DEPLOYMENT_SSH_PRIVATE_KEY` and `DEPLOYMENT_SSH_KNOWN_HOSTS` in the
protected environment named by the caller job. Do not use `secrets: inherit` or
move this job into a cross-repository reusable workflow; GitHub does not pass the
caller repository's environment secrets across that boundary. The deploy action
validates both values before it transfers the already packaged artifact.

The protected deployment action rejects `pull_request`, `pull_request_target`, and
`merge_group` events. The optional validation script runs only in the secret-free
package job, without persisted checkout credentials or GitHub workflow-command file
paths. It should run contract tests and prepare generated output when needed.
`service-root` is resolved and canonicalized after that script completes, so it may
point at either committed source or a generated release directory without escaping
the caller repository. Service artifacts are retained for seven days by default so
manual protected-environment approval can outlive a short queue or weekend; override
`artifact-retention-days` only when the repository has a different approval policy.

Set `upload-artifact: 'false'` in a validation-only job. The action still
tests, packages, and hashes the service. Deployment jobs keep the upload enabled.

## Host-Initiated Artifact Pull

Use `Deployment/Linux/powerforge-service-artifact-pull.sh` when the host must initiate routine deployment and no GitHub runner should SSH into it. Keep the secret-free package job above, but omit its `deploy` job and remove the example `push.paths` filter: every branch-tip commit needs a package run for recovery or a fresh host. Use only one routine deployment lane per service. The host polls the configured workflow for a successful `push` or `workflow_dispatch` run at the current branch-tip commit, downloads its named artifact with size limits, checks the package's source repository, commit, run identity, and SHA-256, and hands the verified files to the same root-owned service promoter. It rechecks the branch immediately before promotion and stops on a detected change. A repeated run with unchanged root-owned configuration is skipped; changing pull or promoter configuration promotes the same package again. A successful rerun of failed jobs can retain a package made by an earlier run attempt, which is recorded separately in deployment metadata.

To deliver packages through private GitHub Releases, give the publishing job `contents: write`, assign the package step the ID `package`, and set `upload-artifact: 'false'` and `publish-release: 'true'`. Keep pull-request validation in a read-only job. Release publishing accepts pushes and manual runs on the private repository's default branch and requires the GitHub CLI on the runner. The action uploads `artifact.tar` and `package.json` from the runner as a prerelease tagged `powerforge-service-<artifact-name>-<sha>-<run-id>-<attempt>`. Set `release-retention-count` to trim published deployment releases in that package's namespace. Releases for the current branch tip are protected from pruning.

Add this top-level step after the package action in the publishing job. Put the same value as `artifact-name` in the parentheses. Its output binds the release bytes to the trusted workflow attempt for that package.

```yaml
- name: Record service release provenance (powerforge-service-example)
  shell: bash
  env:
    PACKAGE_SHA256: ${{ steps.package.outputs.artifact-sha256 }}
  run: |
    [[ $PACKAGE_SHA256 =~ ^[a-f0-9]{64}$ ]]
    printf 'PowerForge service release SHA-256: %s\n' "$PACKAGE_SHA256"
```

Set `PACKAGE_TRANSPORT=github-release` in the host pull configuration and use the same lowercase service package name in `ARTIFACT_NAME`. The pull token uses the same Actions and Contents read permissions. The puller selects the exact successful workflow attempt and verifies both release files against that attempt's provenance before staging. If GitHub has expired the provenance log and the host needs to install the current commit, dispatch a fresh package run on the default branch. An omitted transport keeps the Actions artifact path.

Install `gh`, `git`, `jq`, `curl`, Python 3, the `acl` tools (`getfacl` and `setfacl`), and the promoter on the host. Run the pull script as a dedicated unprivileged deployment account, never as root. The matching promoter configuration under `/etc/powerforge/services/<service>.env` and the pull configuration under `/etc/powerforge/service-pull/<service>.env` must be root-owned, mode `0640`, and readable by only that account's dedicated primary group. No other account may be a member of that group or use it as a primary group. These files and the root-owned token file must not have named or other extended ACL entries, even if `stat` still reports mode `0640`; directory ACLs for traversal remain separate. Give the token a repository-scoped, read-only GitHub credential with Contents and Actions read access. Keep the token and the temporary signed artifact URL out of process arguments. The pull work directory must belong to the deployment account and have mode `0700`. The service release root and its parent chain remain root-controlled. Provision traversal for the deployment account through `SERVICE_ROOT` and any existing `releases` directory; the promoter grants that account only the ACL access needed to traverse each newly extracted release and read its `_powerforge/deployment.json`. If current metadata is inaccessible, the pull fails closed rather than redeploying unchanged bytes. The two example configuration files in `Deployment/Linux` show the separate pull and promotion settings.

For a service named `example`, provision a separate `example-deploy` account and primary group, then extend the host setup above:

```bash
install -o root -g root -m 0755 \
  Deployment/Linux/powerforge-service-artifact-pull.sh \
  /usr/local/sbin/powerforge-service-artifact-pull
install -d -o root -g root -m 0750 /etc/powerforge/service-pull
install -d -o root -g root -m 0755 /var/lib/powerforge/service-pull
install -d -o example-deploy -g example-deploy -m 0700 /var/lib/powerforge/service-pull/example
setfacl -m u:example-deploy:--x /etc/powerforge/services
setfacl -m u:example-deploy:--x /etc/powerforge/service-pull
chgrp example-deploy /etc/powerforge/services/example.env
install -o root -g example-deploy -m 0640 \
  Deployment/Linux/powerforge-service-artifact-pull.env.example \
  /etc/powerforge/service-pull/example.env
```

Set the example pull configuration to the actual repository, branch, workflow, artifact, and work root. Add `ARTIFACT_PULL_STAGE_ROOT=/var/lib/powerforge/service-pull/example/.stage` to the matching root-owned promoter configuration. The puller requires this staging path to be inside its private work root, preventing another account from reserving a predictable `/tmp` name. Every poll invokes the promoter's recovery-only mode before reading GitHub, so an interrupted promotion can settle before stale staging is removed; it also clears abandoned bounded download directories while holding the per-service lock. The puller records the exact pull and promoter config digests in deployment metadata; the root promoter snapshots both live files and rejects promotion unless those bytes match, closing the privileged handoff race. Provision `/etc/powerforge/service-pull/example.token` separately as root:`example-deploy` mode `0640`, without passing the token on a command line. The named ACL grants traversal of the shared promoter-config directory without exposing other services' configuration files; `setfacl` is required on the host. Keep the promoter's example config at root:`example-deploy` mode `0640` after subsequent updates.

For the pull lane, grant the fixed promoter command to `example-deploy` instead of the `powerforge-example` SSH account used by the push lane. Validate it with `visudo -cf` and `sudo -l -U example-deploy`:

```sudoers
example-deploy ALL=(root) NOPASSWD: /usr/local/sbin/powerforge-service-deploy --service example
example-deploy ALL=(root) NOPASSWD: /usr/local/sbin/powerforge-service-deploy --service example --recover-only
```

```bash
/usr/local/sbin/powerforge-service-artifact-pull example
```

A host timer can run that command after the account, token, GitHub CLI, package job, service unit, promoter, sudoers rule, and health provenance endpoint have been staged and checked. Package runs for an older commit, a failed workflow, a detected changed branch, mismatched artifact metadata, or an unavailable artifact are not promoted. Artifacts expire according to the package job's retention setting; after expiry, rerun the package workflow on the reviewed branch tip or publish a durable release artifact before attempting recovery. Until the public hostname is active, configure the promoter's local health URL and leave public health URLs empty; add public verification only after the route is live. This route does not configure Apache, certificates, backup, DNS, or the application health response for you. Cover those in the server-recovery manifest and test rollback before enabling unattended pulls.

## Promotion And Rollback

The package action binds the archive SHA-256 to the source repository, exact source
SHA, and workflow run in an immutable artifact sidecar. The deployment action verifies
that binding before it writes SSH credentials, then emits the runtime deployment
metadata and transfers both files. Each run uploads into a unique remote staging
directory; a deployment-account lock serializes the atomic handoff into the fixed
root-promoter path.

The root promoter:

1. Validates the root-owned service configuration and dedicated workflow staging path.
2. Copies the workflow files into root-only staging before checksum or archive inspection.
3. Rejects checksum mismatches, path traversal, links, and special files.
4. Extracts a timestamped release and writes `_powerforge/deployment.json`.
5. Atomically switches `current` and restarts the configured systemd unit.
6. Requires local and public health endpoints to report the promoted source SHA and workflow run identity.
7. Restores the previous symlink and restarts it when deployment or health verification fails.
8. Stops the service after a failed first deployment and removes the failed release.
9. Retains the configured number of known-good releases.

The promoter mutates only the configured `SERVICE_ROOT`, its lock and root-only
transaction/staging roots, and the PowerForge-owned
`SYSTEMD_CONFIG_ROOT/<unit>.d/powerforge-read-write-paths.conf`. It reloads systemd
after changing or restoring that drop-in. Environment files, private keys, API
credentials, queues, databases, registration stores, and other mutable state remain
external and must be covered by the server-recovery manifest. Recovery planning must
also preserve the service configuration and systemd unit/drop-ins; transaction state
is temporary and is either committed or replayed by the next promoter invocation.

## Recovery Coverage

### Host-local bootstrap entrypoint

Use the same reviewed server-recovery manifest for installation and recovery.
`server bootstrap` generates the existing review plan by default; it does not
install anything until `--apply` is supplied:

```bash
powerforge-web server bootstrap --manifest ./server-recovery.json --out ./bootstrap-review
sudo powerforge-web server bootstrap --manifest /etc/powerforge/server-recovery.json --apply --output json
```

Apply runs on the Linux target, not over SSH. Install the reviewed manifest as a
root-owned regular file under root-owned, non-group/world-writable ancestors.
The installed CLI and its assemblies must also be trusted operator-owned inputs.
Provision the manifest's protected credential files separately: do not put secret
values in command arguments or the manifest. Keep application data, web settings,
collector credentials, and recovery keys in their existing separate locations.

The shared command reuses the planner's account, package, repository, managed-file,
systemd, deployment, and lock ordering. It rejects unresolved manual/sensitive
steps before applying any work, rather than partially installing an incomplete
profile. At least one required verification command or URL is mandatory. After
bootstrap it runs the same verification engine locally and returns failure if
required checks fail. Local verification can also be invoked separately:

For a private repository, pre-provision the SSH identity and pinned host-key
file under root-owned, non-writable, non-symlink paths. Bootstrap checks those
paths before Git reads them. On rerun, a repository declared with `branch`
must be clean, on that branch, and not ahead of or divergent from its remote;
bootstrap fast-forwards it before installing managed files. It compares the
declared URL with Git's stored origin URL, before `insteadOf` transport rewrites.
A repository declared with `ref` is checked out at that revision instead. Updates reject
incoming tracked paths that collide with existing ignored files, including
secrets. Set `enforceDisabled: true` on an intentionally inactive systemd unit
when recovery must stop and disable an existing installation before other work
begins. Disabled timers are handled before services; both persistent and
runtime enablement are cleared. Each declared package command repeats the
stop/disable check after it runs, including when the package command fails;
bootstrap repeats the check before repository changes and before verification.
An absent unit with an enablement symlink in systemd's unit search paths fails
closed; remove the stale link before retrying rather than silently accepting a
future auto-start.
After verification commands and URLs, bootstrap reasserts the disabled state
before reporting success; a failed check also triggers that final attempt.
The generated bootstrap script attempts the same reconciliation when any step
exits early, while retaining the original failure status. If reconciliation
itself fails, inspect the host and stop the unit before retrying.
When operation locks are declared, `bootstrap --apply` retains the engine-owned
lock through the bootstrap shell, verification commands and URLs, and final
reconciliation. The reviewable standalone plan script holds its lock through
its own EXIT reconciliation; run `--apply` for the additional verification
window. Combining `enforceDisabled` with
`deploy.operationLockOwner: command` is unsupported and fails plan validation.
Standalone `server verify` does not change unit state. This is not an activation
barrier during a package or verification command. Do not install a
package that deliberately starts an `enforceDisabled` unit as part of this
profile. Inspect the host after a failed bootstrap before retrying.

```bash
powerforge-web server verify --manifest ./server-recovery.json --local --fail-on-failure --output json
```

The command does not make whole-host bootstrap transactional. Package/account
changes made before a later failure may remain; inspect the host and use the
reviewed recovery plan before retrying. Service promotion still uses its existing
transaction recovery and rollback. A profile needing interactive certificate
issuance or a manual secret restore remains a review plan until that prerequisite
is supplied. It does not silently skip those steps or activate DNS/private content.

For a recoverable service, the repository recovery manifest should include:

- the promoter and root-owned service configuration
- the systemd unit and any Apache or nginx reverse-proxy configuration
- certificate names and renewal dry-runs
- encrypted capture of service environment files and private key material
- encrypted capture of non-rebuildable mutable state
- plain capture of service status, current symlink, and deployment metadata
- bootstrap, deploy, local health, public health, and provenance verification commands

Use `powerforge-web server inspect`, `capture`, `bootstrap-plan`, `restore-secrets-plan`, `deploy`, and `verify` to prove that deployment and disaster recovery describe the same runtime.
