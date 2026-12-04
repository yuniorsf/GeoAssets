/** The claims of a `Bearer <jwt>` Authorization header (not verified — the gateway and the hosts do that). */
export function bearerClaims(authorization: string | undefined): Record<string, unknown> {
  const token = /^Bearer (.+)$/.exec(authorization ?? '')?.[1];
  if (!token) return {};
  const payload = token.split('.')[1] ?? '';
  return JSON.parse(Buffer.from(payload, 'base64url').toString('utf8')) as Record<string, unknown>;
}

/** The `aud` claim as a list: one audience is a string, several (a grant naming more than one API) an array. */
export function audiences(claims: Record<string, unknown>): string[] {
  const aud = claims.aud;
  return Array.isArray(aud) ? aud.map(String) : typeof aud === 'string' ? [aud] : [];
}

/**
 * The audiences a token for `scope` (`api://<id>/access_as_user`) may name for its API: the id — what Entra's v2 tokens and
 * the stack's IdP (the API resource's name) put in `aud` — or the API's `api://<id>` URI.
 */
export function apiAudiencesOf(scope: string): string[] {
  const uri = scope.replace(/\/[^/]+$/, '');
  return [uri.replace(/^api:\/\//, ''), uri];
}
