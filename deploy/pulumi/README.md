# deploy/pulumi — GeoAssets Infrastructure as Code & Deployment (C# / .NET)

Unified Pulumi (.NET 10, `Pulumi.AzureNative`, `Pulumi.Kubernetes`) replacing Terraform (`deploy/terraform/*`) and the imperative Helm wrapper (`deploy/helm/release.sh`).

## Architecture: 3 Projects Connected via `StackReference`

| Project | Stacks | Responsibility |
|---|---|---|
| `src/GeoAssets.Deploy.InfraShared` | `shared` | Shared Azure Container Registry (`Standard`, Entra-only, no admin/anonymous pull, `Protect = true`). |
| `src/GeoAssets.Deploy.InfraEnv` | `staging`, `production` | VNet/Subnets/Private DNS, AKS (Azure CNI Overlay + Cilium + OIDC + Workload Identity + Azure Policy), Postgres Flexible Server 16 (`jit=off`, `POSTGIS,PG_TRGM`, `Protect = true`), Service Bus Standard + `$Default` correlation filters + alerts, RBAC-only Key Vaults (app + TLS), Application Gateway WAF_v2 (Prevention), and distributor silos (`SiloComponent`). |
| `src/GeoAssets.Deploy.Workloads` | `kind`, `staging`, `production` | Kubernetes namespace (`restricted` PSS), Azure Key Vault CSI `SecretProviderClass` CRDs, optional OTel Collector, and ordered `Helm.V3.Release` deployments (`kernel` → `silo-*` → `neutral-operator` → `gateway` → `web`) pinning immutable image digests and preserving EF Core `pre-install`/`pre-upgrade` migration hooks. |
| `src/GeoAssets.Deploy.Core` | library | Strongly typed `ComponentResource` classes and CIDR/silo/digest validators shared by all projects. |
| `tests/GeoAssets.Deploy.Tests` | xUnit | Offline `Pulumi.Testing.IMocks` unit & security compliance tests (replacing `terraform test` and `trivy config`). |

## State & Secrets Backend (Self-Managed on Azure)

State is stored in an Entra-only Azure Storage Account (ZRS, TLS 1.2+, versioning, soft-delete, IP firewall, `CanNotDelete` lock) with one container per project/environment (`pulumi-infra-shared`, `pulumi-infra-staging`, `pulumi-infra-production`, `pulumi-workloads-staging`, `pulumi-workloads-production`). Secrets in state are envelope-encrypted via Azure Key Vault KMS (`azurekeyvault://<kv>.vault.azure.net/keys/pulumi-secrets-key`).

### One-time Bootstrap

```bash
RG=rg-geoassets-pulumi-state \
SA=stgeoassetspulumi \
KV=kv-geoassets-pulumi-kms \
ALLOWED_IPS="203.0.113.10/32" \
OPERATOR_OBJECT_ID="<entra-object-id>" \
deploy/pulumi/scripts/bootstrap-backend.sh
```

## Apply Order (Azure)

1. **`infra-shared`** (`shared`): copy `Pulumi.shared.yaml.example` → `Pulumi.shared.yaml` (git-ignored) and run `pulumi up`.
2. **`infra-env` Pass 1** (`tlsCertificatesImported: false`): copy `Pulumi.staging.yaml.example` → `Pulumi.staging.yaml` and run `pulumi up`. Provisions VNet, AKS, Postgres, Service Bus, Key Vaults, Workload Identities, and silos.
3. **Import TLS certs & service-caller secret** into `tlsKeyVaultName` (`app-tls`, `api-tls`) and `keyVaultName` (`neutral-operator-service-auth-client-secret`).
4. **`infra-env` Pass 2** (`tlsCertificatesImported: true`): run `pulumi up` to provision Application Gateway WAF_v2 and point DNS records to `appGatewayPublicIpAddress`.
5. **`workloads`** (`staging` / `production`): triggered automatically on `v*` tags via `.github/workflows/release.yml` (or locally with `pulumi up`).

## Adding a Silo

Add an entry under `geoassets-infra-env:silos` in `Pulumi.<env>.yaml` (and its name under `geoassets-workloads:silos`), plus its `deploy/helm/geoassets-kernel/values-silo-<company>.yaml` and gateway route. No code changes required.

## Password Rotation

Bump `administratorPasswordVersion` on `sharedPostgres` or a silo's `postgres` config and run `pulumi up` in `infra-env`: the `RandomPassword` keeper fingerprint changes, rotating the server password and rewriting all Key Vault connection string secrets atomically. Then roll pods (`kubectl rollout restart`) after CSI sync (~2m).

## Local `kind` & Verification

- Full static checks: `deploy/pulumi/scripts/check.sh`
- Local cluster bootstrap + deploy via `workloads/kind`: `deploy/helm/kind/up.sh`
- Local release rehearsal by digest: `scripts/release-local.sh v0.0.0-local`
