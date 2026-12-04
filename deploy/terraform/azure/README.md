# deploy/terraform/azure — the pilot's Azure environments (XD01-556)

Terraform for the COELBA silo pilot (epic XD01-550) on Azure, region **Brazil South**: a `shared` root (the container
registry both environments pull from) and one root per environment, `staging` and `production`, built from the modules
below. **Nothing here has been applied**: it is validated and scanned, not planned against a subscription (none exists
yet, see "Checks").

```
deploy/terraform/azure/
├── backend.hcl.example     # backend settings; the real backend.hcl is git-ignored
├── shared/                 # container registry (one, for both environments)
├── staging/                # environment "staging" + silo coelba
├── production/             # environment "production" + silo coelba
└── modules/
    ├── environment/        # the shared tier of one environment (composes the modules below)
    ├── silo/               # one distributor silo: node pool, Postgres, subscriptions, Key Vault, identity
    ├── network/            # VNet, subnets, private DNS zones
    ├── aks/                # cluster, system + shared pools, egress IP, AcrPull
    ├── postgres/           # Flexible Server, PostGIS allow-list, databases, connection string secrets
    ├── servicebus/         # namespace + workflow topic
    ├── servicebus-consumer/# one host's SAS rule, subscriptions with their filters, connection string secret
    ├── key-vault/          # RBAC vault + private endpoint + audit log
    ├── workload-identity/  # user-assigned identity, federated credential, Key Vault Secrets User
    └── app-gateway/        # WAF_v2 gateway + WAF policy (prevention), certificates from Key Vault
```

`deploy/terraform/tier2-silo` (FieldService.Server into an existing cluster) is not used by the pilot.

## What an environment contains

| Piece | Shared tier (`modules/environment`) | Each silo (`modules/silo`) |
|---|---|---|
| Resource group | `rg-<prefix>-<stg\|prd>` | `rg-<prefix>-<env>-silo-<company>` |
| Network | VNet `/16`: `snet-aks` /22, `snet-postgres` /24 (delegated), `snet-app-gateway` /24, `snet-private-endpoints` /24; private DNS zones for Postgres and Key Vault | (uses the environment's) |
| AKS | `aks-<prefix>-<env>`: Azure CNI Overlay + Cilium (network policy), OIDC issuer + workload identity, Key Vault CSI driver (rotation 2 min), Azure RBAC only (local accounts off), authorized API server ranges, Container Insights (Logs and Events streams only), Azure Policy add-on, patch auto-upgrade; pools `system` (CriticalAddonsOnly) and `shared` (label `geoassets.io/tier=shared`), zones 1–3; one static egress IP | pool `s<company>`, label and taint `geoassets.io/silo=<company>` (`NoSchedule`) |
| Postgres Flexible Server 16 | `psql-<prefix>-<env>-shared`: databases `geoassets` (kernel), `geoassets_neutral_operator` (add `geoassets_ipbilling` through `shared_databases` when IpBilling.Server moves) | `psql-<prefix>-<env>-<company>`: database `geoassets_<company>` |
| Postgres settings | private access only (delegated subnet), `azure.extensions = POSTGIS,PG_TRGM` (what the migrations create), backups 14 days, no geo-redundant copy, `log_connections`, `log_checkpoints`, `connection_throttle.enable` on, TLS required | same |
| Service Bus | Standard namespace `sb-<prefix>-<env>`, topic `geoassets.workflow`; subscriptions `kernel-ledger`, `kernel-apply`, `neutral-operator-applied`, `neutral-operator-rejected` | `silo-<company>-ledger`, `silo-<company>-apply` |
| Key Vault | `kv-<prefix>-<env>`: the shared tier's secrets and the TLS certificates | `kv-<prefix>-<env>-<company>`: the silo's own secrets |
| Workload identities | `id-kernel` (`geoassets/geoassets-server`), `id-neutral-operator` (`geoassets/geoassets-neutral-operator`) | `id-silo-<company>` (`silo-<company>/geoassets-server`) |
| Application Gateway | `agw-<prefix>-<env>`, WAF_v2, WAF policy in Prevention mode (Microsoft_DefaultRuleSet 2.1), TLS 1.2+ (`AppGwSslPolicy20220101S`), HTTP→HTTPS redirect; `app` → Web, `api` → API gateway | (silos are reached through the API gateway: `X-Tenant-Domain`, `/silos/{domain}/tiles/**`) |

The subscriptions mirror `deploy/broker/Config.json` (the local emulator): each subscription's only rule is a
correlation filter on the message's subject. The rule is written as `$Default`, so it replaces the TrueFilter rule Azure
creates with every subscription instead of sitting next to it.

| Subscription | Subject admitted |
|---|---|
| `kernel-ledger`, `silo-<company>-ledger` | `geoassets.workflow.order-state-changed.v1` |
| `kernel-apply`, `silo-<company>-apply` | `geoassets.assets.mutation-batch-requested.v1` |
| `neutral-operator-applied` | `geoassets.assets.mutation-batch-applied.v1` |
| `neutral-operator-rejected` | `geoassets.assets.mutation-batch-rejected.v1` |

Unlike the emulator (`PT1H`), messages live 14 days (`P14D`) and expired ones are dead-lettered: a host can be down for
a while without losing what was published meanwhile.

### Secrets and how the hosts read them

Every secret is read by the pods through the Key Vault CSI driver (`SecretProviderClass` with the workload identity's
client id; the charts are XD01-553). No pod has a Kubernetes secret written by Terraform, and no vault accepts anything
but RBAC.

| Vault | Secret | Host setting | Written by |
|---|---|---|---|
| shared | `kernel-connection-string` | GeoAssets.Server `ConnectionStrings__GeoAssets` | Terraform |
| shared | `kernel-servicebus-connection-string` | GeoAssets.Server `WorkflowServiceBus__ConnectionString`, `WorkflowServiceBusConsumer__ConnectionString` | Terraform |
| shared | `neutral-operator-connection-string` | NeutralOperator.Server `ConnectionStrings__NeutralOperator` | Terraform |
| shared | `neutral-operator-servicebus-connection-string` | NeutralOperator.Server `WorkflowServiceBus__ConnectionString`, `WorkflowServiceBusConsumer__ConnectionString` | Terraform |
| shared | `neutral-operator-service-auth-client-secret` | NeutralOperator.Server `ServiceAuth__ClientSecret` (the `GeoAssets.ServiceCaller` registration's secret) | an operator, see "Apply order" |
| shared | `app-tls`, `api-tls` (certificates) | Application Gateway listeners | an operator, see "Apply order" |
| silo | `geoassets-connection-string` | the silo kernel's `ConnectionStrings__GeoAssets` | Terraform |
| silo | `servicebus-connection-string` | the silo kernel's `WorkflowServiceBus__ConnectionString`, `WorkflowServiceBusConsumer__ConnectionString` | Terraform |

The topic name is `geoassets.workflow` for every host (`WorkflowServiceBus__TopicName`,
`WorkflowServiceBusConsumer__TopicName`). The subscription settings are those of the local stacks: kernel
`WorkflowServiceBusConsumer__SubscriptionName=kernel-ledger` and `…__Consumers__AssetMutationApply__SubscriptionName=kernel-apply`;
NeutralOperator.Server `…__Consumers__OccupancyApplySagaApplied__SubscriptionName=neutral-operator-applied` and
`…__Consumers__OccupancyApplySagaRejected__SubscriptionName=neutral-operator-rejected`; a silo `silo-<company>-ledger` and
`silo-<company>-apply` (`deploy/distributor-silo/broker.env.example`).

Each host's broker connection string is a SAS rule scoped to the topic (send + listen, never manage), not the
namespace's root key. It carries `EntityPath=geoassets.workflow`, which the Service Bus SDK accepts because it is the
topic name the hosts pass.

## Prerequisites

- Terraform >= 1.9 (validated with 1.17.2), Azure CLI.
- An Azure subscription. Terraform reads it from the environment, so neither id is ever written into a file:
  `export ARM_SUBSCRIPTION_ID=<subscription id> ARM_TENANT_ID=<tenant id>` (in CI also `ARM_CLIENT_ID` and
  `ARM_USE_OIDC=true` with a federated credential; no client secret). This is the subscription's tenant, not the CIAM
  tenant the apps sign users in with.
- The principal running Terraform needs **Contributor + User Access Administrator** (or Owner) on the subscription: it
  creates role assignments (AKS network access, AcrPull on the shared registry, Key Vault roles). It gives itself
  Key Vault Secrets Officer on every vault it creates, to write the secrets.
- It must reach the vaults: its egress CIDR goes in `deployer_ip_ranges` (the vaults' firewalls deny everything else),
  or it runs inside the VNet with `deployer_ip_ranges = []` (then the vaults have no public access at all). The same
  applies to the AKS API server (`api_server_authorized_ip_ranges`) for whoever runs `kubectl`/`helm`.

## State: one-time bootstrap

Remote state lives in an Azure Storage account created once, by hand, before any root is initialised. Entra-only
access (no shared keys), TLS 1.2, no public blobs, versioning and soft delete. The state holds secrets (Postgres admin
passwords, Service Bus SAS keys, see "Accepted findings"), so treat the account as a secret store.

```bash
RG=<state resource group>; SA=<state storage account, 3-24 lowercase letters/digits>
az group create --name "$RG" --location brazilsouth
az storage account create --name "$SA" --resource-group "$RG" --location brazilsouth \
  --sku Standard_ZRS --kind StorageV2 --min-tls-version TLS1_2 --https-only true \
  --allow-blob-public-access false --allow-shared-key-access false
az storage account blob-service-properties update --account-name "$SA" --resource-group "$RG" \
  --enable-versioning true --enable-delete-retention true --delete-retention-days 30 \
  --enable-container-delete-retention true --container-delete-retention-days 30
az role assignment create --assignee <object id of whoever runs Terraform> --role "Storage Blob Data Contributor" \
  --scope "$(az storage account show --name "$SA" --resource-group "$RG" --query id -o tsv)"
az storage container create --name tfstate --account-name "$SA" --auth-mode login
# Optional: restrict the account's network to the operators'/CI's CIDRs
# (az storage account update --default-action Deny, az storage account network-rule add --ip-address <cidr>).
```

Then copy `backend.hcl.example` to `backend.hcl` (git-ignored) with those names. Each root has its own state key:

```bash
cd deploy/terraform/azure/<shared|staging|production>
terraform init -backend-config=../backend.hcl -backend-config=key=<shared|staging|production>.tfstate
```

The backend locks the state with a blob lease; `use_azuread_auth = true` keeps it on Entra auth.

## Plan

Copy each root's `terraform.tfvars.example` to `terraform.tfvars` (git-ignored by the repository's `*.tfvars` rule)
and fill it in. Nothing in it is a secret, but it names the subscription's resources, so it stays out of the
repository.

```bash
cd deploy/terraform/azure/staging
terraform plan -out=staging.tfplan
```

## Apply order

Applying is a human decision; nothing here has been applied.

1. **`shared`**: `terraform apply` → note `registry_id`; it goes into both environments' `container_registry_id`.
2. **`staging`**, first pass, `tls_certificates_imported = false`: everything except the Application Gateway, which
   can't be created before its certificates exist. A first apply can fail on a secret with 403 while the
   just-created Key Vault Secrets Officer assignment propagates (up to a few minutes): apply again.
3. **Certificates and service-caller secrets** (outside Terraform; obtaining the certificates is out of scope):
   ```bash
   KV=$(terraform output -raw key_vault_name)
   az keyvault certificate import --vault-name "$KV" --name app-tls --file app.pfx
   az keyvault certificate import --vault-name "$KV" --name api-tls --file api.pfx
   # From a file, never on the command line (shell history, process list); delete the file afterwards.
   az keyvault secret set --vault-name "$KV" --name neutral-operator-service-auth-client-secret --file ./client-secret.txt
   ```
   The operator needs Key Vault Certificates Officer and Secrets Officer on the vault, and the same network access.
4. **`staging`**, second pass, `tls_certificates_imported = true`: creates the gateway (if it fails to read a certificate,
   its identity's new Key Vault role is still propagating: apply again); point the `app`/`api` DNS records at
   `app_gateway_public_ip_address`.
5. **Workloads** (the charts are XD01-553): annotate each service account with its identity's client id
   (`kernel_identity_client_id`, …, `silos.<company>.identity_client_id`), mount the secrets above through a
   `SecretProviderClass`, run silo workloads with a toleration and node selector for `geoassets.io/silo=<company>`,
   and expose the Web and the API gateway as internal load balancers on fixed addresses of the node subnet: by
   default host 1000 and 1001 of `snet-aks` (staging `10.41.3.232` and `10.41.3.233`, production `10.40.3.232` and
   `10.40.3.233`; `service.beta.kubernetes.io/azure-load-balancer-internal: "true"` +
   `service.beta.kubernetes.io/azure-load-balancer-ipv4`), or set `web_backend_ip_address`/`gateway_backend_ip_address`.
   The database migrations stay manual, as in CLAUDE.md, from a pod or a host inside the VNet.
6. **`production`**: steps 2–5 again.

Postgres servers, databases, Key Vaults and the registry carry `prevent_destroy`: `terraform destroy` refuses them. To
really remove one, take a backup, remove the `lifecycle` block in a reviewed change, and apply.

## Adding a silo

One module call in the environment's root, next to `silo_coelba`, and its outputs added to `output "silos"`:

```hcl
module "silo_cemar" {
  source = "../modules/silo"

  platform  = module.environment.silo_platform
  name      = "cemar"   # 2-10 lowercase letters/digits: the COMPANY of deploy/distributor-silo
  node_pool = { vm_size = "Standard_D4s_v5", min_count = 1, max_count = 2 }
  postgres  = { sku_name = "GP_Standard_D2ds_v5", storage_mb = 65536, high_availability = false }
}
```

That call creates the silo's resource group, tainted node pool, Flexible Server and database `geoassets_cemar`, its
vault with the connection string and broker secrets, subscriptions `silo-cemar-ledger`/`silo-cemar-apply` with their
SAS rule, and the workload identity federated to `silo-cemar/geoassets-server`. Then: the silo's deployment
(XD01-553), the gateway's `Destinations:GeoAssets:Silos` entry, and the kernel registration of
`deploy/distributor-silo`. A silo costs roughly its node pool, OS disk, server and private endpoint: ≈ $455/month in
staging sizing (see below). `modules/silo/tests/silo.tftest.hcl` checks what one call produces.

Removing a silo: delete its workloads, back up its database, drop the `prevent_destroy` blocks in a reviewed change,
then remove the module call. Its vault stays soft-deleted (name reserved) for 90 days.

## Checks

Run on 2026-12-04 with Terraform 1.17.2, azurerm 4.81.0, random 3.9.1, trivy 0.77.0.

| Check | Command | Result |
|---|---|---|
| Format | `terraform fmt -check -recursive deploy/terraform/azure` | pass |
| Validate | `terraform init -backend=false && terraform validate` in `shared`, `staging`, `production` | pass (all three) |
| Lock files | `terraform providers lock -platform=linux_amd64 -platform=darwin_arm64 -platform=darwin_amd64`, then `terraform init -backend=false -lockfile=readonly` | pass |
| Module test | `terraform init -backend=false && terraform test` in `modules/silo` (mocked providers, plan only) | 2 passed |
| Static scan | `trivy config deploy/terraform/azure`, and per environment root with `--tf-vars` setting `tls_certificates_imported = true` so the Application Gateway is scanned too | 7 findings per environment root, all accepted below (4 other check ids found and fixed) |
| tflint | not run: not installed here (no Homebrew formula on this machine) | **skipped** |
| Plan | not run: no Azure subscription exists yet | **skipped** |

To run tflint: install it from its GitHub releases, put a `.tflint.hcl` in `deploy/terraform/azure` enabling the
azurerm ruleset (`plugin "azurerm" { enabled = true, source = "github.com/terraform-linters/tflint-ruleset-azurerm", version = "<latest>" }`),
then `tflint --init && tflint --recursive`.

trivy 0.77 has no checks for Application Gateway/WAF, Service Bus or Container Registry; those were reviewed by hand.

### Fixed findings

| Id | Finding | Fix |
|---|---|---|
| AZU-0019 | Postgres `log_connections` off | set `on` |
| AZU-0021 | Postgres connection throttling off | `connection_throttle.enable = on` |
| AZU-0024 | Postgres `log_checkpoints` off | set `on` |
| AZU-0066 | AKS without the Azure Policy add-on | `azure_policy_enabled = true` |

### Accepted findings

| Id | Finding | Why it is accepted |
|---|---|---|
| AZU-0017 (LOW, 5 per environment) | Key Vault secrets without an expiry date | An expired secret can no longer be read, so the CSI driver would fail the pods; expiry rotates nothing. Rotation is explicit: `terraform apply -replace=…random_password.administrator` (Postgres) or regenerating the topic rule's key, then the CSI driver picks the new value up within 2 minutes. |
| AZU-0065 (MEDIUM) | AKS API server is public | It answers only `api_server_authorized_ip_ranges` (never `0.0.0.0/0`, enforced by validation), with Entra-only authentication (local accounts off). A private cluster needs a runner and operators inside the VNet (VPN/Bastion), which the pilot doesn't have. |
| AZU-0067 (LOW) | AKS without a customer-managed disk encryption set | Node disks are encrypted at rest with platform-managed keys; customer-managed keys (a Key Vault key + disk encryption set) add key operations nobody runs yet. Nodes hold no data: the databases are Flexible Servers. |

Other accepted risks, found by review rather than by the scanner:

- **Secrets in state.** The Postgres admin passwords (`random_password`) and the Service Bus SAS keys (computed by the
  topic rules) are in the state. Both come from the hosts reading plain connection strings. Moving the hosts to
  workload identity for Service Bus (`ServiceBusClient(namespace, credential)`) and Entra authentication for Postgres
  would remove them, and allow `local_auth_enabled = false` and `password_auth_enabled = false`. That's a code change,
  not in this ticket.
- **The hosts connect as the server admin.** One login per server, as in the local stacks (`Username=postgres`).
  Per-host roles need a Postgres provider with network access to the private servers; not done here.
- **A SAS rule on the topic can listen on every subscription of it.** SAS can't be scoped below the topic, so a silo's
  key could read the kernel's subscriptions. RBAC (Azure Service Bus Data Receiver on one subscription) can, once the
  hosts use workload identity.
- **Service Bus Standard has no private endpoint.** Its IP firewall admits only the cluster's egress IP (and
  `servicebus_extra_ip_ranges`). Premium (private endpoint) is ~$680/month more per environment. Azure documents IP
  firewall rules for Standard and Premium (virtual network rules are Premium only); confirm at the first apply.
- **Container Registry Standard has no private endpoint or firewall**; pulls need Entra (AcrPull), admin user and
  anonymous pull are off. Premium adds both.
- **The shared tier is one trust domain.** The kernel's and NeutralOperator.Server's identities read the whole shared
  vault (including the TLS certificates' private keys). Silos don't: each has its own vault and identity.
- **WAF request bodies.** Prevention mode inspects the first 128 KB of a body and lets larger bodies (up to Kestrel's
  limits) through unblocked (`request_body_enforcement = false`), because Projects (layer scope up to ~6.5 MB) and
  bulk import chunks exceed the WAF's 2 MB limit. Watch `ApplicationGatewayFirewallLog` in staging for false positives
  (GeoJSON, layer rules) before production and add exclusions rather than switching to Detection.
- **No NSGs** on the subnets: no subnet has a public address except through the Application Gateway, and AKS manages
  its own NSG on the nodes.

## Estimated cost and size

**An estimate, not a plan.** Prices are Azure Retail Prices API list prices (pay-as-you-go, USD), region
`brazilsouth` (Private Link and Load Balancer meters are global), read on 2026-12-04 from
`https://prices.azure.com/api/retail/prices`; 730 hours/month; node pools at their autoscale minimum; no reservations
or savings plans; egress bandwidth, Service Bus operations beyond the 13M included, and Postgres backup storage beyond
the free allowance (100 % of provisioned storage) not counted.

| Staging | USD/month |
|---|---:|
| AKS control plane, Free tier (the `FreeTierInfrastructureCost Uptime SLA` meter, $0.05/h, effective 2026-10-01; may not apply) | 36.50 |
| Nodes: system 1× D2s_v5, shared 1× D4s_v5, coelba 1× D4s_v5 | 558.45 |
| Node OS disks: 3× P10 (AKS's default 128 GB) | 102.15 |
| Postgres shared: Burstable B2s + 64 GB | 116.18 |
| Postgres coelba: General Purpose D2ds_v5 + 64 GB | 189.18 |
| Service Bus Standard (base unit) | 9.81 |
| Application Gateway WAF_v2: fixed + ~1 capacity unit (min 0) | 536.11 |
| Public IPs: 2 | 7.30 |
| Private endpoints: 2 | 14.60 |
| Load balancers AKS creates: 2 (public egress, internal) | 36.50 |
| Log Analytics: assumed 10 GB/month (first 5 GB free), 30-day retention | 23.00 |
| Private DNS zones, Key Vault operations | 2.00 |
| **Total** | **≈ 1,632** |

| Production | USD/month |
|---|---:|
| AKS control plane, Standard tier (uptime SLA) | 73.00 |
| Nodes: system 2× D2s_v5, shared 2× D4s_v5, coelba 2× D4s_v5 | 1,116.90 |
| Node OS disks: 6× P10 | 204.30 |
| Postgres shared: General Purpose D2ds_v5 + 128 GB | 203.17 |
| Postgres coelba: General Purpose D4ds_v5 + 256 GB | 406.34 |
| Service Bus Standard (base unit) | 9.81 |
| Application Gateway WAF_v2: fixed + 2 reserved instances (20 capacity units) | 735.84 |
| Public IPs: 2 | 7.30 |
| Private endpoints: 2 | 14.60 |
| Load balancers AKS creates: 2 | 36.50 |
| Log Analytics: assumed 60 GB/month, 90-day retention | 300.00 |
| Private DNS zones, Key Vault operations | 2.00 |
| **Total** | **≈ 3,110** |

Shared root: Container Registry Standard + ~20 GB of images ≈ **$22/month**.

Levers: zone-redundant HA on both production servers adds ≈ $610/month; `os_disk_size_gb = 64` (P6) on the pools
saves ≈ $100/month in production; the WAF_v2 fixed price ($0.72/h, ≈ $526/month) is the largest single fixed cost of
each environment. In brazilsouth a General Purpose D2ds_v5 ($0.24/h) costs less than a Burstable B2ms ($0.28/h).

**Resource count** (counted from the configuration, not from a plan): an environment's shared tier is 54 Terraform
resources before the certificates and 60 with the Application Gateway; a silo is 23. Each environment root therefore
manages ≈ 77 resources after the first apply and ≈ 83 after the second, plus ≈ 23 per further silo; the shared root
manages 2. AKS creates more on its own in its node resource group (VM scale sets, load balancers, NSG), which
Terraform doesn't manage.
