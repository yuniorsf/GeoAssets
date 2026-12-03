/**
 * The personas of deploy/test/idp/users.json the web suite signs in as (password E2E_PASSWORD). The first three are
 * XD01-526/531's (tests/GeoAssets.Testing.Oidc/OidcPersonas.cs); cemar-viewer and cemar-partner were added for this suite
 * (XD01-532, seeded by deploy/test/db/seed/kernel.sql and silo-cemar.sql).
 */
export interface Persona {
  readonly username: string;
  /** The `name` claim — what the top bar shows once signed in. */
  readonly displayName: string;
}

export const personas = {
  /** Administrator, no organization: the shared kernel's catalog. */
  kernelAdmin: { username: 'kernel-admin', displayName: 'Kernel Admin' },
  /** Supervisor of CEMAR (the cemar.local silo's owner): features:read + features:edit, no features:delete. */
  cemarOperator: { username: 'cemar-operator', displayName: 'CEMAR Operator' },
  /** ReadOnly member of CEMAR: reads the silo, may write nothing. */
  cemarViewer: { username: 'cemar-viewer', displayName: 'CEMAR Viewer' },
  /** Supervisor of a partner organization: reads all of CEMAR, may edit only scope e2e-scope-a (grants of the silo). */
  cemarPartner: { username: 'cemar-partner', displayName: 'CEMAR Partner' },
} as const satisfies Record<string, Persona>;

export type PersonaKey = keyof typeof personas;

/** The CEMAR distributor silo of the stack (gateway routes by X-Tenant-Domain and /silos/cemar.local/tiles/). */
export const cemarSilo = 'cemar.local';
