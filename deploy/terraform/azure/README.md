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
    ├── aks/                # cluster, system + shared pools, egress IP, AcrPull, Azure Policy assignments
    ├── postgres/           # Flexible Server, PostGIS allow-list, databases, connection string secrets (write-only)
    ├── servicebus/         # namespace + workflow topic + backlog/dead-letter alerts
    ├── servicebus-consumer/# one host's SAS rule, subscriptions with their filters, connection string secret
    ├── key-vault/          # RBAC vault + private endpoint + audit log + officers
    ├── workload-identity/  # user-assigned identity, federated credential, Key Vault Secrets User
    └── app-gateway/        # WAF_v2 gateway + WAF policy (prevention), certificates from the TLS vault
```

`deploy/terraform/tier2-silo` (FieldService.Server into an existing cluster) is not used by the pilot.

## What an environment contains

| Piece | Shared tier (`modules/environment`) | Each silo (`modules/silo`) |
|---|---|---|
| Resource group | `rg-<prefix>-<stg\|prd>` | `rg-<prefix>-<env>-silo-<company>` |
| Network | VNet `/16`: `snet-aks` /22, `snet-postgres` /24 (delegated), `snet-app-gateway` /24, `snet-private-endpoints` /24; private DNS zones for Postgres and Key Vault | (uses the environment's) |
| AKS | `aks-<prefix>-<env>`: Azure CNI Overlay + Cilium (network policy), OIDC issuer + workload identity, Key Vault CSI driver (rotation 2 min), Azure RBAC only (local accounts off), authorized API server ranges, Container Insights (Logs and Events streams only), control-plane `kube-audit-admin` and `guard` logs, patch auto-upgrade; Azure Policy: *internal load balancers only* (Deny) and *pod security restricted* (Audit); pools `system` (CriticalAddonsOnly) and `shared` (label `geoassets.io/tier=shared`), zones 1–3; one static egress IP | pool `s<company>`, label and taint `geoassets.io/silo=<company>` (`NoSchedule`) |
| Postgres Flexible Server 16 | `psql-<prefix>-<env>-shared`: databases `geoassets` (kernel), `geoassets_neutral_operator`, `geoassets_fieldservice` (XD01-617; add `geoassets_ipbilling` through `shared_databases` when IpBilling.Server moves) | `psql-<prefix>-<env>-<company>`: database `geoassets_<company>` |
| Postgres settings | private access only (delegated subnet), `azure.extensions = POSTGIS,PG_TRGM` (what the migrations create), backups 14 days, no geo-redundant copy, `log_connections`, `log_checkpoints`, `connection_throttle.enable` on, TLS required; admin password ephemeral, never in state | same |
| Service Bus | Standard namespace `sb-<prefix>-<env>`, topic `geoassets.workflow` (5 GB); subscriptions `kernel-ledger`, `kernel-apply`, `neutral-operator-applied`, `neutral-operator-rejected`; alerts on backlog and dead letters | `silo-<company>-ledger`, `silo-<company>-apply` |
| Key Vault | `kv-<prefix>-<env>` (the shared tier's app secrets) and `kv-<prefix>-<env>-tls` (the TLS certificates, read only by the Application Gateway) | `kv-<prefix>-<env>-<company>`: the silo's own secrets |
| Workload identities | `id-kernel` (`geoassets/kernel` and `geoassets/kernel-migrations`), `id-neutral-operator` (`geoassets/neutral-operator` and `geoassets/neutral-operator-migrations`), `id-field-service` (`geoassets/field-service` and `geoassets/field-service-migrations`, XD01-617), all on the shared app-secret vault | `id-silo-<company>` (`geoassets/silo-<company>` and `geoassets/silo-<company>-migrations`), on the silo's vault |
| Application Gateway | `agw-<prefix>-<env>`, WAF_v2, WAF policy in Prevention mode (Microsoft_DefaultRuleSet 2.1), TLS 1.2+ (`AppGwSslPolicy20220101S`), HTTP→HTTPS redirect; `app` → Web, `api` → API gateway | (silos are reached through the API gateway: `X-Tenant-Domain`, `/silos/{domain}/tiles/**`) |

Maintenance windows don't overlap: Kubernetes upgrades Sunday 00:00–04:00 and node images Saturday 00:00–04:00
(Brasília), Postgres Tuesday 06:00 UTC.

### Subscriptions and their filters

The subscriptions mirror `deploy/broker/Config.json` (the local emulator). Azure creates every subscription with a
`$Default` rule that admits everything; Terraform overwrites that rule in place (`azapi_update_resource`) with a
correlation filter, so each subscription admits only its message type, and the apply subscriptions only the batches
addressed to their catalog (the `catalogInstanceId` application property the publisher sets from the batch's address).

| Subscription | Subject (`label`) | Also requires |
|---|---|---|
| `kernel-ledger`, `silo-<company>-ledger` | `geoassets.workflow.order-state-changed.v1` | — |
| `kernel-apply` | `geoassets.assets.mutation-batch-requested.v1` | `catalogInstanceId` = the kernel's `GeoAssets:Catalog:InstanceId` (`kernel_catalog_instance_id`, default `default`) |
| `silo-<company>-apply` | `geoassets.assets.mutation-batch-requested.v1` | `catalogInstanceId` = the silo's tenant domain (`tenant_domain`, its `GeoAssets:Catalog:InstanceId`) |
| `neutral-operator-applied` | `geoassets.assets.mutation-batch-applied.v1` | — |
| `neutral-operator-rejected` | `geoassets.assets.mutation-batch-rejected.v1` | — |

The hosts' apply consumers still skip batches addressed elsewhere; the filter keeps them from being delivered at all.
Unlike the emulator (`PT1H`), messages live 14 days (`P14D`) and expired ones are dead-lettered: a host can be down for
a while without losing what was published meanwhile. Two metric alerts notify `alert_email_addresses`: more than 1,000
active messages on the topic (15-minute average) and any dead-lettered message. Service Bus platform metrics split by
entity (the topic), not by subscription: the subscription is found with Service Bus Explorer.

### Secrets and how the hosts read them

Every secret is read by the pods through the Key Vault CSI driver (`SecretProviderClass` with the workload identity's
client id; the charts are XD01-553). No pod has a Kubernetes secret written by Terraform, and no vault accepts anything
but RBAC.

| Vault | Secret | Host setting | Written by |
|---|---|---|---|
| shared | `kernel-connection-string` | GeoAssets.Server `ConnectionStrings__GeoAssets` | Terraform (write-only) |
| shared | `kernel-servicebus-connection-string` | GeoAssets.Server `WorkflowServiceBus__ConnectionString`, `WorkflowServiceBusConsumer__ConnectionString` | Terraform |
| shared | `neutral-operator-connection-string` | NeutralOperator.Server `ConnectionStrings__NeutralOperator` | Terraform (write-only) |
| shared | `neutral-operator-servicebus-connection-string` | NeutralOperator.Server `WorkflowServiceBus__ConnectionString`, `WorkflowServiceBusConsumer__ConnectionString` | Terraform |
| shared | `neutral-operator-service-auth-client-secret` | NeutralOperator.Server `ServiceAuth__ClientSecret` (the `GeoAssets.ServiceCaller` registration's secret) | an operator, see "Apply order" |
| shared | `field-service-connection-string` | FieldService.Server `ConnectionStrings__FieldService` (XD01-617) | Terraform (write-only) |
| shared | `field-service-service-auth-client-secret` | FieldService.Server `ServiceAuth__ClientSecret` | an operator, see "Apply order" |
| TLS | `app-tls`, `api-tls` (certificates) | Application Gateway listeners | an operator, see "Apply order" |
| silo | `geoassets-connection-string` | the silo kernel's `ConnectionStrings__GeoAssets` | Terraform (write-only) |
| silo | `servicebus-connection-string` | the silo kernel's `WorkflowServiceBus__ConnectionString`, `WorkflowServiceBusConsumer__ConnectionString` | Terraform |

The topic name is `geoassets.workflow` for every host (`WorkflowServiceBus__TopicName`,
`WorkflowServiceBusConsumer__TopicName`). The subscription settings are those of the local stacks: kernel
`WorkflowServiceBusConsumer__SubscriptionName=kernel-ledger` and `…__Consumers__AssetMutationApply__SubscriptionName=kernel-apply`;
NeutralOperator.Server `…__Consumers__OccupancyApplySagaApplied__SubscriptionName=neutral-operator-applied` and
`…__Consumers__OccupancyApplySagaRejected__SubscriptionName=neutral-operator-rejected`; a silo `silo-<company>-ledger` and
`silo-<company>-apply` (`deploy/distributor-silo/broker.env.example`). FieldService.Server has no subscription and no
broker connection: its outbox sends the mutation batches to the kernel over HTTP (XD01-617).

### Database connections (XD01-605)

The `postgres` module writes `Maximum Pool Size=<max_pool_size>` (default 30) into every connection string. It also sets
`jit=off` on every server. Changing `max_pool_size` rotates the server's password and rewrites its connection strings
in the same apply, as adding a database does.

Those connection strings are the server administrator's, the role that runs the migrations and so owns the tables —
which row-level security doesn't restrict unless a table forces it. Use them as the migration Jobs' key
(`migrations.secretKey`) and, for the pilot, as the hosts' `connectionString` too (XD01-608: the hosts stay on the owner
role); before go-live check the administrator's `rolbypassrls` and, if it is false, run `ALTER TABLE geo_entity NO FORCE
ROW LEVEL SECURITY` (`deploy/helm/geoassets-kernel/README.md` "Secrets"). A later switch to a non-owner role uses a role
this code doesn't create: `NOSUPERUSER NOBYPASSRLS`, created and granted by the administrator as that README says
(XD01-601).

Each replica of a host opens at most `max_pool_size` connections. A kernel replica also holds two unpooled `LISTEN`
connections. The sum over everything sharing a server must stay below its `max_connections`, minus Azure's reserved
connections and room for migrations and operators:

| Server | Hosts (Helm `replicaCount`) | Peak with the defaults |
|---|---|---:|
| shared | kernel (2) and NeutralOperator.Server (2), plus each migration Job while it runs | 2 × (30 + 2) + 2 × 30 = 124 |
| silo (one per company) | the silo kernel (2) | 2 × (30 + 2) = 64 |

Azure sets `max_connections` from the SKU's memory: read the SKU's default in Azure's limits page for flexible
servers before raising `max_pool_size`, a `replicaCount` or the number of hosts on a server. Every SKU in these roots
allows more than the peaks above. Without a cap, one silo under load took every connection its Postgres had in the
pilot rehearsal (XD01-558, gate 4: `53300 sorry, too many clients already`).

Each host's broker connection string is a SAS rule scoped to the topic (send + listen, never manage), not the
namespace's root key. It carries `EntityPath=geoassets.workflow`, which the Service Bus SDK accepts because it is the
topic name the hosts pass. See "The broker is not a tenant boundary" for what that key can still do.

## Prerequisites

- Terraform >= 1.11 (write-only arguments and ephemeral values; validated with 1.17.2), Azure CLI.
- An Azure subscription. Terraform reads it from the environment, so neither id is ever written into a file:
  `export ARM_SUBSCRIPTION_ID=<subscription id> ARM_TENANT_ID=<tenant id>` (in CI also `ARM_CLIENT_ID` and
  `ARM_USE_OIDC=true` with a federated credential; no client secret). This is the subscription's tenant, not the CIAM
  tenant the apps sign users in with.
- Roles of the principal running Terraform, on the subscription:
  - **Contributor**, for the resources themselves;
  - **Resource Policy Contributor**, for the two Azure Policy assignments on the cluster;
  - **Role Based Access Control Administrator, constrained** to the roles this code assigns: AcrPull
    `7f951dda-4ed3-4680-a7ca-43fe172d538d`, Network Contributor `4d97b98b-1d4f-4787-a291-c67834d212e7`, Key Vault
    Secrets User `4633458b-17de-408a-b874-0445c86b69e6`, Key Vault Secrets Officer
    `b86a8fe4-44ce-4948-aee5-eccb2c155cd7`, Key Vault Certificates Officer `a4417e6f-fecd-4de8-b567-7b0420556985` (public
    built-in role ids). Never an unconstrained User Access Administrator or Owner. Assigned once by an Owner:

    ```bash
    ROLES='7f951dda-4ed3-4680-a7ca-43fe172d538d, 4d97b98b-1d4f-4787-a291-c67834d212e7, 4633458b-17de-408a-b874-0445c86b69e6, b86a8fe4-44ce-4948-aee5-eccb2c155cd7, a4417e6f-fecd-4de8-b567-7b0420556985'
    az role assignment create --assignee <object id of the Terraform principal> \
      --role "Role Based Access Control Administrator" --scope "/subscriptions/$ARM_SUBSCRIPTION_ID" \
      --condition-version 2.0 --condition "(
     ( !(ActionMatches{'Microsoft.Authorization/roleAssignments/write'}) )
     OR ( @Request[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals {$ROLES} )
    ) AND (
     ( !(ActionMatches{'Microsoft.Authorization/roleAssignments/delete'}) )
     OR ( @Resource[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals {$ROLES} )
    )"
    ```
- `key_vault_officer_object_ids`: the principals managing the vaults' content, one assignment each: Key Vault Secrets
  Officer on the app-secret vaults, Key Vault Certificates Officer on the TLS vault. **The Terraform principal must be
  in it** (it writes the connection strings); add the operators who import certificates and set the service-caller
  secret.
- Network: the vaults' firewalls admit only `deployer_ip_ranges`, the AKS API server only
  `api_server_authorized_ip_ranges`, Service Bus only the cluster's egress IP and `servicebus_extra_ip_ranges`. CIDRs
  must be /8 or longer. **The first apply needs `deployer_ip_ranges`** (the VNet it would otherwise run from doesn't exist
  yet); afterwards Terraform can run from inside the VNet with `deployer_ip_ranges = []`, which removes the vaults'
  public access altogether.

## State: one-time bootstrap

Remote state lives in one Azure Storage account created once, by hand, before any root is initialised, with **one
container per root** (`tfstate-shared`, `tfstate-staging`, `tfstate-production`), each with its own role assignment,
so a staging pipeline can't read or write production's state. CI needs a fixed egress address (a self-hosted runner,
or a NAT) to be admitted by the account's network rules. Entra-only access (no shared keys), TLS 1.2, no public
blobs, versioning and soft delete, a network restricted to the operators' and CI's CIDRs, and a `CanNotDelete` lock.
The state no longer holds the Postgres passwords (write-only), but still holds the Service Bus SAS keys: treat the
account as a secret store.

```bash
RG=<state resource group>; SA=<state storage account, 3-24 lowercase letters/digits>
az group create --name "$RG" --location brazilsouth
az storage account create --name "$SA" --resource-group "$RG" --location brazilsouth \
  --sku Standard_ZRS --kind StorageV2 --min-tls-version TLS1_2 --https-only true \
  --allow-blob-public-access false --allow-shared-key-access false \
  --default-action Deny --bypass None
az storage account network-rule add --account-name "$SA" --resource-group "$RG" --ip-address <operator/CI address or CIDR>  # one per range
az storage account blob-service-properties update --account-name "$SA" --resource-group "$RG" \
  --enable-versioning true --enable-delete-retention true --delete-retention-days 30 \
  --enable-container-delete-retention true --container-delete-retention-days 30
SA_ID=$(az storage account show --name "$SA" --resource-group "$RG" --query id -o tsv)
for ROOT in shared staging production; do
  az storage container-rm create --storage-account "$SA" --resource-group "$RG" --name "tfstate-$ROOT"  # management plane
  az role assignment create --assignee <object id of the principal that runs this root> \
    --role "Storage Blob Data Contributor" --scope "$SA_ID/blobServices/default/containers/tfstate-$ROOT"
done
az lock create --name state-cannot-delete --lock-type CanNotDelete --resource "$SA_ID"
```

Then copy `backend.hcl.example` to `backend.hcl` (git-ignored) with those names and initialise each root with its own
container:

```bash
cd deploy/terraform/azure/<shared|staging|production>
terraform init -backend-config=../backend.hcl -backend-config=container_name=tfstate-<shared|staging|production>
```

The backend locks the state with a blob lease; `use_azuread_auth = true` keeps it on Entra auth.

## Plan

Copy each root's `terraform.tfvars.example` to `terraform.tfvars` (git-ignored by the repository's `*.tfvars` rule)
and fill it in. Nothing in it is a secret, but it names the subscription's resources and principals, so it stays out of
the repository.

```bash
cd deploy/terraform/azure/staging
terraform plan -out=staging.tfplan
```

**When the operator's or CI's IP changes**, the plan can't refresh the vaults (their firewalls refuse the new address).
Open the firewalls first without refreshing, then plan as usual:

```bash
# deployer_ip_ranges updated in terraform.tfvars
terraform apply -refresh=false \
  -target=module.environment.module.key_vault -target=module.environment.module.tls_key_vault \
  -target=module.silo_coelba.module.key_vault
```

### Workload identities and the Helm releases (XD01-557)

Each identity of `modules/workload-identity` serves one Helm release of `deploy/helm` and federates **two** service
accounts of the releases' namespace (`geoassets`, where `deploy/helm` installs every release): the release's own — the
charts' default name is the release name — and its migration Jobs' hook account, `<release>-migrations`, which mounts
the same Key Vault secrets through the CSI driver before the release's pods exist (XD01-554). The callers pass the
release (`kernel_release` = `kernel`, `neutral_operator_release` = `neutral-operator`, `field_service_release` =
`field-service`; a silo's is `silo-<name>`) and, only when the chart's `serviceAccount.name` is set, the pods' account
(`kernel_service_account`, `neutral_operator_service_account`, `field_service_service_account`, the silo's
`service_account`; null = the release name). The two credentials are
created one after the other (Entra refuses concurrent federated-credential writes on one identity).
`modules/silo/tests/silo.tftest.hcl` checks the subjects (output `federated_subjects`).

The identities the release workflow itself signs in as (pushing images, deploying with Helm) are not in this
configuration: `docs/runbooks/release.md` "Go-live setup".

## Apply order

Applying is a human decision; nothing here has been applied.

1. **`shared`**: `terraform apply` → note `registry_id`; it goes into both environments' `container_registry_id`.
2. **`staging`**, first pass, `tls_certificates_imported = false`: everything except the Application Gateway, which
   can't be created before its certificates exist. A first apply can fail on a secret with 403 while the
   just-created Key Vault officer assignments propagate (up to a few minutes): apply again.
3. **Certificates and service-caller secrets** (outside Terraform; obtaining the certificates is out of scope):
   ```bash
   TLS=$(terraform output -raw tls_key_vault_name); KV=$(terraform output -raw key_vault_name)
   az keyvault certificate import --vault-name "$TLS" --name app-tls --file app.pfx
   az keyvault certificate import --vault-name "$TLS" --name api-tls --file api.pfx
   # From a file, never on the command line (shell history, process list); delete the file afterwards.
   az keyvault secret set --vault-name "$KV" --name neutral-operator-service-auth-client-secret --file ./client-secret.txt
   # FieldService.Server's GeoAssets.ServiceCaller registration (XD01-617), the same way.
   az keyvault secret set --vault-name "$KV" --name field-service-service-auth-client-secret --file ./client-secret.txt
   ```
   The operator must be in `key_vault_officer_object_ids` and inside `deployer_ip_ranges`.
4. **`staging`**, second pass, `tls_certificates_imported = true`: creates the gateway (if it fails to read a certificate,
   its identity's new Key Vault role is still propagating: apply again); point the `app`/`api` DNS records at
   `app_gateway_public_ip_address`.
5. **Workloads** (the charts are XD01-553): annotate each service account with its identity's client id
   (`kernel_identity_client_id`, …, `silos.<company>.identity_client_id`), mount the secrets above through a
   `SecretProviderClass`, run silo workloads with a toleration and node selector for `geoassets.io/silo=<company>`,
   set each silo's `GeoAssets__Catalog__InstanceId` to the `tenant_domain` given to its module (else its apply
   subscription receives nothing), and expose the Web and the API gateway as internal load balancers on fixed
   addresses of the node subnet: by default host 1000 and 1001 of `snet-aks` (staging `10.41.3.232` and `10.41.3.233`,
   production `10.40.3.232` and `10.40.3.233`; `service.beta.kubernetes.io/azure-load-balancer-internal: "true"` +
   `service.beta.kubernetes.io/azure-load-balancer-ipv4`), or set `web_backend_ip_address`/`gateway_backend_ip_address`.
   A public `LoadBalancer` Service is refused by the cluster's policy. The releases' migration Jobs (XD01-554) migrate
   the databases. The workloads are deployed by the release workflow (XD01-557): `deploy/helm/environments/<env>` and
   `docs/runbooks/release.md` "Go-live setup".
6. **First-apply checks**: `az servicebus topic subscription rule show … --name '$Default'` shows
   `filterType: CorrelationFilter` with the expected label and properties on every subscription (the API merges the
   rule; confirm the default `1=1` SQL filter no longer applies), and the namespace accepted its IP rules.
7. **`production`**: steps 2–6 again. Decide on geo-redundant backup *before* the first production apply:
   `geo_redundant_backup_enabled` can only be set when a server is created.

Postgres servers, databases, Key Vaults and the registry carry `prevent_destroy`: `terraform destroy` refuses them. To
really remove one, take a backup, remove the `lifecycle` block in a reviewed change, and apply.

## Rotation

- **Postgres admin password**: bump `administrator_password_version` in the server's object (`shared_postgres` or the
  silo's `postgres`). The apply sends a new ephemeral password to the server and rewrites every connection string
  secret of that server; neither ever reaches the state. **Adding a database to a server does the same**, on purpose:
  a new secret written alone would carry a password the server never received.
- **Service Bus key**: `az servicebus topic authorization-rule keys renew --key PrimaryKey …`, then `terraform apply`
  (the secret follows the rule's new connection string).
- **After either**, the old credential stops working at once for *new* connections. The CSI driver rewrites the mounted
  file within 2 minutes, but the hosts read their connection strings once, at startup (`ConnectionStrings__*` from an
  environment variable synced from the mount, or a file without reload), so their pods must restart — e.g. Stakater Reloader on the synced secret, or
  `kubectl rollout restart`. Until they do, pooled connections keep working and new ones fail: rotate in a quiet window.

## Adding a silo

One module call in the environment's root, next to `silo_coelba`, and its outputs added to `output "silos"`:

```hcl
module "silo_cemar" {
  source = "../modules/silo"

  platform      = module.environment.silo_platform
  name          = "cemar"                  # 2-10 lowercase letters/digits: the COMPANY of deploy/distributor-silo
  tenant_domain = var.cemar_tenant_domain  # the silo's TENANT_DOMAIN = its GeoAssets:Catalog:InstanceId
  node_pool     = { vm_size = "Standard_D4s_v5", min_count = 1, max_count = 2 }
  postgres      = { sku_name = "GP_Standard_D2ds_v5", storage_mb = 65536, high_availability = false }
}
```

That call creates the silo's resource group, tainted node pool, Flexible Server and database `geoassets_cemar`, its
vault with the connection string and broker secrets, subscriptions `silo-cemar-ledger`/`silo-cemar-apply` (the latter
filtered on its tenant domain) with their SAS rule, and the workload identity federated to
`geoassets/silo-cemar` and `geoassets/silo-cemar-migrations`. Then: the silo's deployment (XD01-553), the gateway's `Destinations:GeoAssets:Silos`
entry, and the kernel registration of `deploy/distributor-silo`. A silo costs roughly its node pool, OS disk, server and
private endpoint: ≈ $455/month in staging sizing (see below). `modules/silo/tests/silo.tftest.hcl` checks what one call
produces. **Before a second silo**, split the broker per silo (next section) and give silos subnets of their own.

Removing a silo: delete its workloads, back up its database, drop the `prevent_destroy` blocks in a reviewed change,
then remove the module call. Its vault stays soft-deleted (name reserved) for 90 days.

## The broker is not a tenant boundary

Every host, silos included, holds a Send + Listen key on the one shared topic. With it a host can **receive and
complete** messages on *any* subscription of the topic — a silo can drain `kernel-apply`, `neutral-operator-*` or
another silo's subscriptions — and **send any message**: a forged `AssetMutationBatchRequestedV1` addressed to the
kernel or to another silo (`catalogInstanceId` is only an application property the sender sets), or a forged
applied/rejected reply to NeutralOperator.Server's approval saga. Every ledger subscription also sees every order's
state changes. The correlation filters only keep honest traffic apart; they are not access control.

Accepted for the pilot: one silo (COELBA), running the same image, operated by the same team. **Required before a
second silo is onboarded** (not done here): a topic per silo, fed by auto-forwarding subscriptions on the shared topic
(`forward_to`, filtered as today), the silo holding a **Listen-only** rule on its own topic and a **Send-only** rule on
the shared topic. The hosts already read separate publisher (`WorkflowServiceBus`) and consumer
(`WorkflowServiceBusConsumer`) settings, so this needs no code change. Even then a silo can send forged messages on the
shared topic; closing that needs per-sender topics or the receivers checking the sender against what they sent
(workload identity + RBAC per entity, see "Secrets in state" below, makes all of it simpler).

## Checks

Run on 2026-12-04 with Terraform 1.17.2, azurerm 4.81.0, azapi 2.14.0, random 3.9.1, trivy 0.77.0.

| Check | Command | Result |
|---|---|---|
| Format | `terraform fmt -check -recursive deploy/terraform/azure` | pass |
| Validate | `terraform init -backend=false && terraform validate` in `shared`, `staging`, `production` (azapi validates the `$Default` rule body against its API schema here) | pass (all three) |
| Lock files | `terraform providers lock -platform=linux_amd64 -platform=darwin_arm64 -platform=darwin_amd64`, then `terraform init -backend=false -lockfile=readonly` | pass |
| Module test | `terraform init -backend=false && terraform test` in `modules/silo` (mocked providers, plan only; covers the ephemeral password and write-only secrets, the apply filter, reserved names, and — XD01-557 — the federated subjects) | 4 passed (2026-12-04, XD01-557) |
| Static scan | `trivy config deploy/terraform/azure`, and per environment root with `--tf-vars` setting `tls_certificates_imported = true` so the Application Gateway is scanned too | 7 findings per environment root, all accepted below (4 other check ids found and fixed) |
| tflint | not run: not installed here (no Homebrew formula on this machine) | **skipped** |
| Plan | not run: no Azure subscription exists yet | **skipped** |

To run tflint: install it from its GitHub releases, put a `.tflint.hcl` in `deploy/terraform/azure` enabling the
azurerm ruleset (`plugin "azurerm" { enabled = true, source = "github.com/terraform-linters/tflint-ruleset-azurerm", version = "<latest>" }`),
then `tflint --init && tflint --recursive`.

trivy 0.77 has no checks for Application Gateway/WAF, Service Bus or Container Registry; those were reviewed by hand
(and by the iac-auditor review of PR #307, whose findings are fixed or accepted below).

### Fixed findings

| Source | Finding | Fix |
|---|---|---|
| trivy AZU-0019, AZU-0021, AZU-0024 | Postgres `log_connections`, connection throttling, `log_checkpoints` off | all `on` |
| trivy AZU-0066 | AKS without the Azure Policy add-on | `azure_policy_enabled = true` |
| review H1 | an azurerm rule named `$Default` fails on create (Azure already made it) | `azapi_update_resource` overwrites it |
| review H2 (step 1) | apply subscriptions received every batch | filtered on `catalogInstanceId`; the remaining risk is written up above |
| review M1 | storage auto-grow would make `storage_mb` drift and, with `prevent_destroy`, block plans | `storage_mb` ignored |
| review M2 | 1 GB topic, no alerting | 5 GB topic; backlog and dead-letter alerts |
| review M3 | Postgres admin passwords in state | ephemeral password, `administrator_password_wo` + `value_wo`, versioned |
| review M4 | one state container, network restriction optional | one container per root with its own role, network restriction and `CanNotDelete` lock in the bootstrap |
| review M5 | public load balancers and pod security unchecked | policies *internal load balancers* (Deny) and *pod security restricted* (Audit) on the cluster |
| review M6 | vault access tied to the running principal; unconstrained User Access Administrator | `key_vault_officer_object_ids`; RBAC Administrator constrained to five roles |
| review (low) | the Application Gateway could read app secrets, the kernel/NO identities the TLS keys | certificates in their own vault |
| review (low) | CIDR checks only refused `0.0.0.0/0`; empty admin groups allowed; silo named `shared`/`tls` allowed | /8 or longer; at least one admin group; reserved names refused |
| review (low) | no control-plane logs; overlapping maintenance windows; no rotation name on user pools | `kube-audit-admin` + `guard`; separate days; `temporary_name_for_rotation` on every pool |

### Accepted findings

| Id | Finding | Why it is accepted |
|---|---|---|
| AZU-0017 (LOW, 5 per environment) | Key Vault secrets without an expiry date | An expired secret can no longer be read, so the CSI driver would fail the pods; expiry rotates nothing. Rotation is explicit (see "Rotation"). |
| AZU-0065 (MEDIUM) | AKS API server is public | It answers only `api_server_authorized_ip_ranges` (/8 or longer, enforced by validation), with Entra-only authentication (local accounts off). A private cluster needs a runner and operators inside the VNet (VPN/Bastion), which the pilot doesn't have. |
| AZU-0067 (LOW) | AKS without a customer-managed disk encryption set | Node disks are encrypted at rest with platform-managed keys; customer-managed keys (a Key Vault key + disk encryption set) add key operations nobody runs yet. Nodes hold no data: the databases are Flexible Servers. |

Other accepted risks, from review rather than the scanner:

- **Secrets in state: the Service Bus SAS keys.** The topic rules' keys are computed attributes, so they are in the
  state (the Postgres passwords no longer are). They exist because the hosts build `ServiceBusClient` from a connection
  string; workload identity for Service Bus (`ServiceBusClient(namespace, credential)`) and Entra authentication for
  Postgres would remove them and allow `local_auth_enabled = false` / `password_auth_enabled = false`. A code change,
  not in this ticket.
- **The broker is not a tenant boundary** — see its section; required before a second silo.
- **The hosts connect as the server admin.** One login per server, as in the local stacks (`Username=postgres`).
  Per-host roles need a Postgres provider with network access to the private servers; not done here.
- **Service Bus Standard has no private endpoint.** Its IP firewall admits only the cluster's egress IP (and
  `servicebus_extra_ip_ranges`). Premium (private endpoint) is ~$680/month more per environment. Azure documents IP
  firewall rules for Standard and Premium (virtual network rules are Premium only); confirm at the first apply.
- **Container Registry Standard has no private endpoint or firewall**; pulls need Entra (AcrPull), admin user and
  anonymous pull are off. Premium adds both.
- **The shared tier is one trust domain.** The kernel's and NeutralOperator.Server's identities both read the shared
  app-secret vault. Silos don't: each has its own vault and identity.
- **WAF request bodies.** Prevention mode inspects the first 128 KB of a body and lets larger bodies (up to Kestrel's
  limits) through unblocked (`request_body_enforcement = false`), because Projects (layer scope up to ~6.5 MB) and
  bulk import chunks exceed the WAF's 2 MB limit. Watch `ApplicationGatewayFirewallLog` in staging for false positives
  (GeoJSON, layer rules) before production and add exclusions rather than switching to Detection.
- **No per-silo subnets or NSGs**: silos share the node and Postgres subnets; Cilium network policies (the charts) are
  the isolation inside the cluster. Subnets and NSGs per silo come before the second silo.
- **WAF extras**: no Bot Manager rule set, no HSTS header rewrite, one WAF policy for both listeners.
- **Staging log quota**: the 1 GB/day cap stops all ingestion when reached, audit logs (Key Vault, `kube-audit-admin`)
  included; production's cap is 5 GB/day.
- **No Postgres diagnostic setting**: `log_connections`/`log_checkpoints` stay in the server's own logs, not in Log
  Analytics.
- **Log Analytics `local_authentication_enabled`** stays at its default (shared-key ingestion allowed).
- **No `CanNotDelete` lock on the Postgres servers**: `prevent_destroy` guards Terraform; a lock would need
  `Microsoft.Authorization/locks/write`, beyond the constrained RBAC Administrator role.
- **Geo-redundant backup** is off in both environments; it must be decided before the first production apply.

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
| Service Bus Standard (base unit; the 5 GB topic costs the same) | 9.81 |
| Application Gateway WAF_v2: fixed + ~1 capacity unit (min 0) | 536.11 |
| Public IPs: 2 | 7.30 |
| Private endpoints: 3 (shared, TLS and coelba vaults) | 21.90 |
| Load balancers AKS creates: 2 (public egress, internal) | 36.50 |
| Log Analytics: assumed 10 GB/month (first 5 GB free), 30-day retention | 23.00 |
| Private DNS zones, Key Vault operations, 2 metric alerts | 2.20 |
| **Total** | **≈ 1,639** |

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
| Private endpoints: 3 | 21.90 |
| Load balancers AKS creates: 2 | 36.50 |
| Log Analytics: assumed 60 GB/month, 90-day retention | 300.00 |
| Private DNS zones, Key Vault operations, 2 metric alerts | 2.20 |
| **Total** | **≈ 3,117** |

Shared root: Container Registry Standard + ~20 GB of images ≈ **$22/month**.

The Log Analytics volumes are assumptions; the control-plane audit logs added by the review raise them by an amount
only a running cluster shows. Levers: zone-redundant HA on both production servers adds ≈ $610/month;
`os_disk_size_gb = 64` (P6) on the pools saves ≈ $100/month in production; the WAF_v2 fixed price ($0.72/h,
≈ $526/month) is the largest single fixed cost of each environment. In brazilsouth a General Purpose D2ds_v5
($0.24/h) costs less than a Burstable B2ms ($0.28/h).

FieldService.Server (XD01-617) adds no billed resource: a database on the shared server, a Key Vault secret and a
workload identity; its pods run on the shared pool, whose autoscale minimum is unchanged.

**Resource count** (counted from the configuration, not from a plan; two vault officers): an environment's shared tier
is 71 Terraform resources before the certificates and 77 with the Application Gateway; a silo is 23. Each environment
root therefore manages ≈ 94 resources after the first apply and ≈ 100 after the second, plus ≈ 23 per further silo; the
shared root manages 2. AKS creates more on its own in its node resource group (VM scale sets, load balancers, NSG),
which Terraform doesn't manage.
