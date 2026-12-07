# Runbook: releasing GeoAssets (XD01-557)

The pilot's release decision (epic XD01-550): **one git tag `v*` releases the shared tier and every silo**. GitHub
Actions builds every image once, pushes it to the container registry under the tag and the commit SHA, and deploys those
images **by digest** with Helm — to staging automatically, to production after the `production` environment's required
reviewer approves. Production gets the digests staging ran; nothing is rebuilt.

- **GitHub Actions does not run on this repository** (a known account issue, not fixed here). The workflow,
  [`.github/workflows/release.yml`](../../.github/workflows/release.yml), is written and checked with `actionlint`, not
  run. Until Actions works, releases are rehearsed with [`scripts/release-local.sh`](../../scripts/release-local.sh)
  against the kind cluster of [`deploy/helm/kind`](../../deploy/helm/kind/README.md): the same build, deploy and smoke
  steps, the same scripts.
- **Nothing for the go-live is created yet**: the OIDC federated credentials, the GitHub environments and their variables
  are [written up below](#go-live-setup) and created with `az` and `gh` at go-live.
- **Never push a `v*` tag to GitHub before the go-live setup**: the day Actions runs, it would start a release against
  environments that don't exist yet. Local rehearsals use local image tags only (no git tag is created or pushed).

## The flow

```
git push origin v1.4.0
        │
        ▼
 prepare ─────────► build (×6, environment "registry") ─────► staging ──────────────► production
 tag format;        server, gateway, web, neutral-operator,   environment "staging"    environment "production":
 commit on          fieldservice, migrations:                 helm upgrade --install   waits for its required
 develop's          built once, pushed as :v1.4.0             every release by         reviewer, then the same
 history            and :<commit SHA>, digests                digest; smoke check      digests, the same steps
                    kept as artifacts
```

| Job | Runs on | Environment | Permissions | What it does |
|---|---|---|---|---|
| `prepare` | `ubuntu-latest` | — | `contents: read` | Refuses a tag that is not `v` + `[0-9A-Za-z._-]` (≤ 128 characters, a valid image tag) or whose commit is not on `develop`'s history; outputs the tag, the commit SHA and its date. |
| `build` (matrix of 6) | `ubuntu-latest` | `registry` | `contents: read`, `id-token: write` | Signs in to Azure through OIDC, `az acr login`, builds with BuildKit for `IMAGE_PLATFORMS` (`linux/amd64`: AKS's pools are amd64), no cache, base images pulled again, provenance (`mode=max`) and SBOM attestations, OCI labels (version = tag, revision = commit), pushes `<ACR>/geoassets/<name>:<tag>` and `:<commit SHA>`, uploads the digest as an artifact (`digest-<name>`, kept 90 days). |
| `staging` | `DEPLOY_RUNS_ON` (default `ubuntu-latest`) | `staging` | `contents: read`, `id-token: write` | Checks out the tag, downloads the digests, then [`.github/actions/helm-release`](../../.github/actions/helm-release/action.yml): OIDC sign-in, Helm/kubectl/kubelogin (pinned versions), `az aks get-credentials` + `kubelogin convert-kubeconfig -l azurecli` (the cluster has no local accounts), writes `HELM_VALUES_<RELEASE>` to files outside the checkout, [`deploy/helm/release.sh`](../../deploy/helm/release.sh) with the digests, [`deploy/helm/smoke.sh`](../../deploy/helm/smoke.sh), and the releases into the job summary. |
| `production` | as staging | `production` (required reviewer) | as staging | `needs: staging`: the same steps with the production environment's variables and the **same digests**. |

- **Pinned actions**: every third-party action by commit SHA (the version in a comment). Top-level `permissions: {}`;
  `id-token: write` only on the jobs that sign in to Azure. `persist-credentials: false` on every checkout.
- **One release at a time**: `concurrency: release`, never cancelled. A tag waits while another builds, deploys or
  awaits its production approval — **reject a waiting production deployment to let the next tag through**. GitHub keeps
  one waiting run: a newer tag replaces an older *waiting* one (the older is cancelled, never half-deployed).
- **Images**: `server` (the kernel and every silo: the same image, the GDAL plugin included — the Dockerfile's default),
  `gateway`, `web`, `neutral-operator`, `fieldservice` (XD01-617), `migrations` ([XD01-554](../../deploy/migrations/README.md)). Multi-arch: set
  `IMAGE_PLATFORMS: linux/amd64,linux/arm64` (every Dockerfile builds for BuildKit's `TARGETARCH`) and add
  `docker/setup-qemu-action`; not needed while every cluster pool is amd64.
- **Deploy**: [`deploy/helm/release.sh`](../../deploy/helm/release.sh) installs the releases of
  `deploy/helm/environments/<env>/` in order — `kernel`, every `silo-<company>` (the kernel chart on top of
  `geoassets-kernel/values-silo-<company>.yaml`), `gateway`, `web`, `neutral-operator`, `field-service` — each
  `helm upgrade --install --wait --timeout 30m --history-max 10 --description "<tag> (<commit>, run <id>)"`, with
  `image.digest` and `migrations.image.digest` set. Each release's pre-install/pre-upgrade migration Jobs run first, one
  at a time, and must finish before anything else of the release changes ([XD01-554](../../deploy/helm/README.md#database-migrations-xd01-554));
  `--timeout` applies to each Job and then to the rollout. The first failing release stops the run, printing its pods,
  Jobs and failed Jobs' logs. **Silos come from the values files**, never from the workflow: a file
  `silo-<company>.yaml` is a release.
- **Values**: committed, per environment, in `deploy/helm/environments/{staging,production}/<release>.yaml` (node pools,
  subscriptions, internal load balancer addresses, the Key Vault `SecretProviderClass` names, network policies);
  everything that names a tenant, an identity or a host — CIAM ids, workload identity client ids, organization ids, host
  names, a silo's database address — is the environment variable `HELM_VALUES_<RELEASE>` (YAML), applied last. The
  public repository holds no id.

### The smoke check

[`deploy/helm/smoke.sh`](../../deploy/helm/smoke.sh) runs after every deploy, in CI and locally. CI has no user token, so
it proves **reachability and authentication**, not data: the gateway authorizes nothing, so a 401 can only come from a
backend that was reached and refused the anonymous caller.

| Check | Expected | What it proves |
|---|---|---|
| `GET <gateway>/healthz` | 200 | the gateway (through the Application Gateway in Azure, Traefik in kind) |
| `GET <gateway>/tiles/style.json` | 401 | the gateway's catch-all reached the shared kernel, which enforces `features:read` |
| `GET <gateway>/api/v/neutral-operator/workflow/service-orders` | 401 | the route to NeutralOperator.Server reaches it |
| `GET <gateway>/api/field-service/sync/service-orders` | 401 | the route to FieldService.Server reaches it (when released) |
| `GET <gateway>/silos/<domain>/tiles/style.json`, each silo | 401 | the gateway lists the silo and reached it; the domains are read from the deployed silo releases (`helm get values`), so a silo missing from the gateway fails here |
| `GET <gateway>/silos/unknown-silo.invalid/tiles/style.json` | 404 | the control: an unknown silo is the gateway's own 404, so the 401s above came from the silos |
| `GET <web>/` | 200 | the Web client (when `WEB_URL` is set) |
| every Deployment of the releases | rolled out | generation observed, every replica updated and available |
| every container of those Deployments | a released digest | the cluster runs what was built, not a previous image |
| every pod Ready | Ready | NeutralOperator.Server's readiness probe is its `/readyz`: Ready = the kernel accepted its registration |

With a user token the tile styles answer 200 — that, a sign-in at the Web client and a look at a silo's map, is the
release owner's manual check after production.

## Cutting a release (once Actions runs)

```bash
git fetch origin
git tag -a v1.4.0 origin/develop -m "Release v1.4.0"   # from develop's history only
git push origin v1.4.0                                 # starts .github/workflows/release.yml
```

Before tagging, list the migrations the release brings (this decides how it can be rolled back, below):

```bash
git diff --name-only <previous tag> origin/develop -- '*/Migrations/*'
```

Then watch the run: staging deploys on its own; approve **Deploy to production** in the run's page (Review deployments)
once staging looks right. A tag is never moved or re-pushed: a fix is a new tag.

## The local equivalent

```bash
deploy/helm/kind/up.sh --env-root ~/WORK/GeoAssets     # once: the cluster, registry, dependencies, Secrets, seed
scripts/release-local.sh v0.1.0-rc.1 --env-root ~/WORK/GeoAssets
scripts/release-local.sh v0.1.0-rc.2 --env-root ~/WORK/GeoAssets   # the next release: the same, no manual step
```

`scripts/release-local.sh <tag>` does the workflow's steps 1, 3 and 4 against kind: builds the five images from the
checkout (refusing uncommitted changes unless `--allow-dirty`, and a local git tag of that name pointing elsewhere),
pushes each to `localhost:5001/geoassets/<name>` as `:<tag>` and `:<commit SHA>` with the same OCI labels, reads their
digests back from the registry, deploys every release of `deploy/helm/kind/values` by digest with
`deploy/helm/release.sh`, and runs `deploy/helm/smoke.sh` through `http://api.localhost:8081` (and the Web at
`http://localhost:8081`). It prints the time of each step. What differs from CI: the images are the machine's
architecture (arm64 on Apple Silicon) and the kernel is built without the GDAL plugin unless `--with-gdal`; the
`HELM_VALUES_<RELEASE>` stand-ins are generated from the git-ignored `deploy/{server,web,neutral-operator}/.env` of
`--env-root` (as `up.sh` does); there is no approval and no Azure. `up.sh` itself installs through
`deploy/helm/release.sh` too.

### Rehearsal (2026-12-04)

On the kind cluster of XD01-553/554 (Apple Silicon, arm64 nodes), already up with the five releases at revision 1 (image
tag `dabd0bee9754`, installed by `up.sh`), CIAM settings from the main checkout's env files. Both tags are builds of the
same application code (`develop` at `4186282c`, the release scripts uncommitted — hence `--allow-dirty` and the SHA tag
`4186282c…-dirty`): the Docker layers were cached and only the OCI labels (version = the tag) differ, so each tag has
digests of its own and every Deployment rolled to new pods. A cold build was not timed here (XD01-554's `up.sh` from
scratch — cluster, registry and every image — took 504 s on this machine); in CI every build is cold (no cache).

| Step | Command | Result |
|---|---|---|
| Tag A | `scripts/release-local.sh v0.1.0-rehearsal.1 --env-root <main checkout> --allow-dirty` | exit 0 in **106 s**: static checks 10 s, build + push 18 s (5 images, `:v0.1.0-rehearsal.1` and `:<SHA>-dirty`, digests read back from the registry), helm 75 s (kernel 22 s, silo-coelba 22 s, gateway 7 s, web 4 s, neutral-operator 20 s — the 10 migration Jobs `No migrations were applied`), smoke 3 s, every check `ok` (gateway 200; kernel, NeutralOperator and `silo-coelba` 401 through the gateway; unknown silo 404; Web 200; 5 Deployments rolled out on the released digests; every pod Ready). Every release at revision 2, description `v0.1.0-rehearsal.1 (4186282c…-dirty)`. |
| `up.sh` still works | `deploy/helm/kind/up.sh --no-build --tag v0.1.0-rehearsal.1 --env-root <main checkout>` | exit 0 in 81 s: its installs now go through `release.sh` (revision 3, by tag); its own 11 checks `ok`. |
| Tag B | `scripts/release-local.sh v0.1.0-rehearsal.2 --env-root <main checkout> --allow-dirty` | exit 0 in **90 s**: static checks 10 s, build + push 13 s, helm 67 s (20 / 20 / 7 / 4 / 16 s), smoke 0 s (every check passed on the first attempt), every check `ok`; revision 4, every container on B's digests. No manual step between A and B. |
| Rollback, release without migrations | `helm rollback web -n geoassets --wait --timeout 5m`, then `helm rollback web 4 …` | 3 s each. After the first, `smoke.sh --digests-dir <B's digests>` failed exactly one check (`web: …/web:v0.1.0-rehearsal.1` is not a released image); after the second (revision 6, "Rollback to 4") every check passed again. |

`smoke.sh` was then changed to leave out a replaced pod still terminating (a rollout's old pod, which turns not Ready
during its `preStop` pause and would fail the run by timing) and re-run against tag B: every check passed. Then, with
everything committed:

| Step | Command | Result |
|---|---|---|
| Tag C, clean checkout | `scripts/release-local.sh v0.1.0-rehearsal.3 --env-root <main checkout>` (no `--allow-dirty`) | exit 0 in **83 s**: static checks 9 s, build + push 14 s (SHA tag = the commit, no `-dirty`), helm 60 s (20 / 19 / 6 / 2 / 13 s, migrations `No migrations were applied`), smoke 0 s, every check `ok`; revision 5 of `kernel`, description `v0.1.0-rehearsal.3 (<commit>)`. |

The cluster was left with every release on tag C's digests, every pod Ready.

## A release failed

The job's log ends with the failing release's pods, Jobs and the failed migration Jobs' logs. `helm history <release> -n
geoassets` shows the revision `failed` and the previous one `deployed` (descriptions name the tags).

- **A migration Job failed** (`pre-upgrade hooks failed`): nothing of that release changed — the previous pods keep
  serving on the previous image; the migrations before the failing one are applied, the failing one rolled back
  ([XD01-554](../../deploy/helm/README.md#database-migrations-xd01-554)). The releases deployed before it in the same run
  stay on the new tag; the ones after it were not touched. Fix forward: a new tag with the fix. A Job the table-rewrite
  guard stopped asks for [`geo-entity-table-rewrites.md`](geo-entity-table-rewrites.md) first.
- **A rollout did not become Ready** (`context deadline exceeded`, pods crash-looping): the Deployment's surge pods never
  replaced the old ones (`maxUnavailable` keeps them serving). Fix forward, or — when the tag brought no migration —
  `helm rollback` that release (below).
- **The smoke check failed**: every release is deployed; the summary names the failing checks. Decide fix forward or
  rollback as below. A 404 on a silo's tiles is usually the gateway's `destinations.geoAssets.silos` missing the silo.
- **`another operation (install/upgrade/rollback) is in progress`**: a run was killed mid-upgrade and left the release
  `pending-upgrade`. `helm history <release> -n geoassets`, then `helm rollback <release> <last deployed revision> -n
  geoassets` clears it; re-run the release.

## Rollback

**Migrations are forward-only.** Nothing ever down-migrates: `helm rollback` restores a release's previous manifests
(its image), and runs no migration Job (the Jobs are `pre-install`/`pre-upgrade` hooks, not `pre-rollback`). After a
rollback, the previous image runs on the newer schema. The epic's decision:

- **Fix forward with a new tag** — the default, and the only option for a release that applied a migration.
- **`helm rollback` only for a release that brought no migration** (the `git diff` above is empty, or its migration
  Jobs' logs say `No migrations were applied`): then the schema is exactly what the previous image ran on.

```bash
helm history kernel -n geoassets                      # the revisions and their tags (descriptions)
# Every release of the tag, in reverse order of deployment (field-service, neutral-operator, web, gateway, silo-*, kernel):
for release in field-service neutral-operator web gateway silo-coelba kernel; do
  helm rollback "$release" -n geoassets --wait --timeout 10m   # no revision = the previous one
done
deploy/helm/smoke.sh --gateway-url https://<api host> --namespace geoassets   # without --digests-dir: any image
```

`helm rollback <release> <revision>` goes back to a given revision (e.g. forward again to the tag rolled back from).
XD01-554's rule — a migration stays compatible with the previous image (add first, drop in a later release) — is what
lets the previous pods run while a release's Jobs run, and what would let a rolled-back image run on an additive
migration in an emergency; it is not a reason to roll back past a migration. A data or schema repair is itself a new
migration in a new tag; never edit `__EFMigrationsHistory` by hand.

## Go-live setup

Created once, at go-live, with `az` and `gh`, by an Owner of the subscription and an admin of the repository. Ids stay
in the shell and in GitHub variables — never in the repository (it is public and scanned). `<owner>/<repo>` is the
GitHub repository; `<…>` are values of that day.

### 1. Azure: one deployment identity per GitHub environment

Each GitHub environment signs in as its own user-assigned managed identity, trusted only for that environment's OIDC
token (`repo:<owner>/<repo>:environment:<name>`) — no client secret anywhere.

```bash
RG=<resource group for the CI identities>; REPO=<owner>/<repo>
for ENV in registry staging production; do
  az identity create --resource-group "$RG" --name "id-github-release-$ENV" --location brazilsouth
  az identity federated-credential create --resource-group "$RG" --identity-name "id-github-release-$ENV" \
    --name "github-$ENV" --issuer https://token.actions.githubusercontent.com \
    --subject "repo:$REPO:environment:$ENV" --audiences api://AzureADTokenExchange
done
principal() { az identity show --resource-group "$RG" --name "id-github-release-$1" --query principalId -o tsv; }

# registry: push to the shared registry (deploy/terraform/azure/shared output registry_id) and nothing else.
az role assignment create --assignee-object-id "$(principal registry)" --assignee-principal-type ServicePrincipal \
  --role AcrPush --scope <registry_id>

# staging / production: the cluster's user credentials, and write access to the releases' namespace only.
for ENV in staging production; do
  AKS_ID=$(az aks show --resource-group <rg-…-stg|prd> --name <aks-…-stg|prd> --query id -o tsv)
  az role assignment create --assignee-object-id "$(principal $ENV)" --assignee-principal-type ServicePrincipal \
    --role "Azure Kubernetes Service Cluster User Role" --scope "$AKS_ID"
  az role assignment create --assignee-object-id "$(principal $ENV)" --assignee-principal-type ServicePrincipal \
    --role "Azure Kubernetes Service RBAC Writer" --scope "$AKS_ID/namespaces/geoassets"
done
```

The AKS API server admits only `api_server_authorized_ip_ranges` (`deploy/terraform/azure`): run the deploy jobs on a
runner with a fixed address in that list — a self-hosted runner in the VNet, or a larger GitHub runner with a static IP —
and name it in `DEPLOY_RUNS_ON`. The Azure CLI's OIDC session lasts about an hour: a deploy job longer than that loses
cluster access (keep `--timeout` and the number of releases within it).

### 2. The cluster: namespace, workload identities, secrets

Once per environment, before the first release (as an AKS admin group member):

```bash
kubectl create namespace geoassets
kubectl label namespace geoassets pod-security.kubernetes.io/enforce=restricted \
  pod-security.kubernetes.io/enforce-version=latest pod-security.kubernetes.io/warn=restricted \
  pod-security.kubernetes.io/audit=restricted
```

Terraform's `modules/workload-identity` federates, for each identity, the release's service account **and** its
migration Jobs' hook account `<release>-migrations` (both in `geoassets`): `kernel` + `kernel-migrations` (output
`kernel_identity_client_id`), `neutral-operator` + `neutral-operator-migrations` (`neutral_operator_identity_client_id`),
`field-service` + `field-service-migrations` (`field_service_identity_client_id`, XD01-617),
`silo-coelba` + `silo-coelba-migrations` (`silos.coelba.identity_client_id`). The charts' defaults name the service
accounts so; `HELM_VALUES_<RELEASE>` sets `serviceAccount.annotations.azure.workload.identity/client-id` (the Jobs'
account takes the same annotations).

One `SecretProviderClass` per release, named as `secretsStoreCsi.secretProviderClass` in the environment's values
(`kernel-secrets`, `silo-coelba-secrets`, `neutral-operator-secrets`, `field-service-secrets`), syncing the vault's secrets
(`deploy/terraform/azure/README.md` "Secrets and how the hosts read them") into the Secret the chart reads. The kernel's,
for example:

```yaml
apiVersion: secrets-store.csi.x-k8s.io/v1
kind: SecretProviderClass
metadata:
  name: kernel-secrets
  namespace: geoassets
spec:
  provider: azure
  parameters:
    clientID: <kernel_identity_client_id>
    tenantId: <subscription tenant id>
    keyvaultName: <key_vault_name>
    objects: |
      array:
        - |
          objectName: kernel-connection-string
          objectType: secret
        - |
          objectName: kernel-servicebus-connection-string
          objectType: secret
  secretObjects:
    - secretName: kernel-secrets
      type: Opaque
      data:
        - objectName: kernel-connection-string
          key: connectionString
        - objectName: kernel-servicebus-connection-string
          key: serviceBusConnectionString
```

`silo-coelba-secrets` reads the silo's vault (`geoassets-connection-string`, `servicebus-connection-string`) with the
silo's identity; `neutral-operator-secrets` the shared vault's `neutral-operator-*` secrets, the service-caller secret
as key `serviceAuthClientSecret`; `field-service-secrets` the shared vault's `field-service-connection-string` (key
`connectionString`) and `field-service-service-auth-client-secret` (key `serviceAuthClientSecret`) with FieldService's
identity — no broker connection.

### 3. GitHub: environments, variables, protection

```bash
REPO=<owner>/<repo>
# Environments; deployments only from v* tags.
for ENV in registry staging production; do
  gh api -X PUT "repos/$REPO/environments/$ENV" --input - <<< '{"deployment_branch_policy":{"protected_branches":false,"custom_branch_policies":true}}'
  gh api -X POST "repos/$REPO/environments/$ENV/deployment-branch-policies" -f name='v*' -f type=tag
done
# production: a required reviewer (the release owner), who may not approve their own run.
gh api -X PUT "repos/$REPO/environments/production" --input - <<< \
  '{"reviewers":[{"type":"User","id":<user id>}],"prevent_self_review":true,"deployment_branch_policy":{"protected_branches":false,"custom_branch_policies":true}}'

# Repository variables.
gh variable set ACR_NAME --repo "$REPO" --body <registry name>
gh variable set DEPLOY_RUNS_ON --repo "$REPO" --body '["self-hosted","geoassets-deploy"]'   # optional

# Per environment (registry: the first three only).
gh variable set AZURE_CLIENT_ID --repo "$REPO" --env staging --body "$(az identity show -g "$RG" -n id-github-release-staging --query clientId -o tsv)"
gh variable set AZURE_TENANT_ID --repo "$REPO" --env staging --body <tenant id>
gh variable set AZURE_SUBSCRIPTION_ID --repo "$REPO" --env staging --body <subscription id>
gh variable set AKS_RESOURCE_GROUP --repo "$REPO" --env staging --body <rg-…-stg>
gh variable set AKS_CLUSTER_NAME --repo "$REPO" --env staging --body <aks-…-stg>
gh variable set GATEWAY_URL --repo "$REPO" --env staging --body https://<api host>
gh variable set WEB_URL --repo "$REPO" --env staging --body https://<app host>
for RELEASE in kernel silo-coelba gateway web neutral-operator field-service; do
  NAME="HELM_VALUES_$(tr 'a-z-' 'A-Z_' <<< "$RELEASE")"
  gh variable set "$NAME" --repo "$REPO" --env staging < "values-staging/$RELEASE.yaml"   # a private file, below
done
```

And a repository ruleset restricting who creates `v*` tags (tag creation is what releases), and forbidding their update
and deletion.

| Variable | Scope | Value |
|---|---|---|
| `ACR_NAME` | repository | the registry's name (`<name>.azurecr.io`) |
| `DEPLOY_RUNS_ON` | repository, optional | the deploy jobs' `runs-on` as JSON; default `"ubuntu-latest"` |
| `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` | `registry`, `staging`, `production` | that environment's identity (above), its tenant, the subscription |
| `AKS_RESOURCE_GROUP`, `AKS_CLUSTER_NAME` | `staging`, `production` | Terraform's `resource_group_name`, `aks_cluster_name` |
| `GATEWAY_URL` | `staging`, `production` | `https://<api host>` (the Application Gateway's `api` listener) |
| `WEB_URL` | `staging`, `production`, optional | `https://<app host>`; also the environment's link in GitHub |
| `HELM_VALUES_KERNEL`, `HELM_VALUES_SILO_<COMPANY>`, `HELM_VALUES_GATEWAY`, `HELM_VALUES_WEB`, `HELM_VALUES_NEUTRAL_OPERATOR`, `HELM_VALUES_FIELD_SERVICE` | `staging`, `production` | one per values file of `deploy/helm/environments/<env>` (a missing one fails the job before deploying) |

Variables are not secrets: GitHub prints them in logs (the public repository's logs are public), except the client id
`azure/login` masks. Nothing in them grants access — the federated credentials do.

What each `HELM_VALUES_<RELEASE>` holds (a private file per environment; `<…>` from Terraform's outputs and the CIAM
registrations of `deploy/server/README.md`):

```yaml
# kernel (silo-<company>: the same, plus the silo block)
serviceAccount:
  annotations:
    azure.workload.identity/client-id: <kernel_identity_client_id | silos.<company>.identity_client_id>
azureAdCiam:
  instance: https://<tenant subdomain>.ciamlogin.com/
  tenantId: <CIAM tenant id>
  clientId: <kernel API registration>
  additionalAudiences: [<NeutralOperator API registration>]
# silo-<company> only:
silo:
  organizationId: <the company's organization id>
networkPolicy:
  egress:
    database:
      to:
        - ipBlock:
            cidr: <the silo's Flexible Server private address>/32
---
# gateway
cors:
  allowedOrigins: [https://<app host>]
azureAdCiam:
  instance: https://<tenant subdomain>.ciamlogin.com/
  tenantId: <CIAM tenant id>
---
# web
gatewayUrl: https://<api host>
signIn:
  authority: https://<tenant subdomain>.ciamlogin.com/<CIAM tenant id>
  clientId: <Web SPA registration>
  apiScope: api://<kernel API registration>/access_as_user
  neutralOperatorApiScope: api://<NeutralOperator API registration>/access_as_user
---
# neutral-operator
serviceAccount:
  annotations:
    azure.workload.identity/client-id: <neutral_operator_identity_client_id>
azureAdCiam:
  instance: https://<tenant subdomain>.ciamlogin.com/
  tenantId: <CIAM tenant id>
  clientId: <NeutralOperator API registration>
serviceAuth:
  enabled: true
  tenantId: <CIAM tenant id>
  clientId: <service-caller registration>
  scope: api://<kernel API registration>/.default
siloSources:
  - tenantDomain: coelba.local
    organizationId: <COELBA's organization id>
---
# field-service (XD01-617): the kernel's API registration (model (a)) unless FieldService gets one of its own
serviceAccount:
  annotations:
    azure.workload.identity/client-id: <field_service_identity_client_id>
azureAdCiam:
  instance: https://<tenant subdomain>.ciamlogin.com/
  tenantId: <CIAM tenant id>
  clientId: <kernel API registration>
serviceAuth:
  enabled: true
  tenantId: <CIAM tenant id>
  clientId: <FieldService's service-caller registration>
  scope: api://<kernel API registration>/.default
```

(Each block is its own variable — the `---` lines only separate them here.)

### 4. First release

Push the first tag; staging's run is the first proof of the AKS values (`deploy/helm/environments/*` are validated by
`deploy/helm/check.sh` — `helm template` + `kubeconform` — but have never met a cluster): the internal load balancers on
`10.4x.3.232`/`.233`, the Application Gateway reaching them (`externalTrafficPolicy: Local`, NetworkPolicies admitting
`snet-app-gateway`), the CSI-synced Secrets for the pods and the migration Jobs. Then sign in at the Web client and
check a silo's map before approving production, and run the CIAM model (b) checks 1–7 of
[`ciam-model-b-rollout.md`](ciam-model-b-rollout.md) ("Checks") in staging, then again after production's first release,
recording them in the sign-off record (XD01-572; the smoke check already covers check 1).

## Adding a silo

One more company is files and variables, not a workflow change:

1. Terraform: its `module "silo_<company>"` call (`deploy/terraform/azure/README.md` "Adding a silo") — the identity is
   federated for `geoassets/silo-<company>` and `geoassets/silo-<company>-migrations`.
2. `deploy/helm/geoassets-kernel/values-silo-<company>.yaml` (a copy of `values-silo-coelba.yaml` with the company's
   tenant domain, subscriptions, node pool label and taint).
3. `deploy/helm/environments/<env>/silo-<company>.yaml` (a copy of `silo-coelba.yaml`) and its gateway destination in
   `environments/<env>/gateway.yaml` (`destinations.geoAssets.silos.<domain>: http://silo-<company>:8080`).
4. Per environment: the `SecretProviderClass` `silo-<company>-secrets`, the variable `HELM_VALUES_SILO_<COMPANY>`, and
   the silo in `HELM_VALUES_NEUTRAL_OPERATOR`'s `siloSources`.
5. The next tag deploys it after the shared kernel, and the smoke check requests its tiles through the gateway.
