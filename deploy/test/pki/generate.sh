#!/usr/bin/env bash
# XD01-531: the test stack's throwaway PKI, written into the stack's own `pki` volume (removed by `down -v`).
#
#   ca.crt         a CA that lives only as long as the volume (10 days at most)
#   idp.crt/.key   the identity provider's TLS certificate, signed by it, for localhost / idp / 127.0.0.1
#   ca-bundle.crt  the image's public roots + ca.crt — the .NET hosts' SSL_CERT_FILE, so they trust the IdP and still
#                  every public CA
#
# TLS is not optional here: the hosts' GeoAssets.ServiceCaller client accepts only an https CIAM instance
# (CiamAuthority.TryCreate), and MSAL.js in the browser refuses a non-https authority. Re-runnable: an existing set is
# kept. Every file is world-readable (the IdP front runs as uid 101, the .NET hosts as 1654) — test material only.
set -euo pipefail

out="${PKI_DIR:-/pki}"
mkdir -p "$out"
if [[ -s "$out/idp.crt" && -s "$out/ca-bundle.crt" ]]; then
  echo "pki: keeping the existing certificates in $out"
  exit 0
fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

openssl req -x509 -newkey rsa:2048 -nodes -days 10 -sha256 \
  -subj "/CN=GeoAssets test stack CA" \
  -addext "basicConstraints=critical,CA:TRUE" -addext "keyUsage=critical,keyCertSign,cRLSign" \
  -keyout "$work/ca.key" -out "$work/ca.crt" 2>/dev/null

openssl req -newkey rsa:2048 -nodes -sha256 -subj "/CN=localhost" \
  -keyout "$work/idp.key" -out "$work/idp.csr" 2>/dev/null
cat > "$work/idp.ext" <<'EOF'
basicConstraints=critical,CA:FALSE
keyUsage=critical,digitalSignature,keyEncipherment
extendedKeyUsage=serverAuth
subjectAltName=DNS:localhost,DNS:idp,IP:127.0.0.1
EOF
openssl x509 -req -in "$work/idp.csr" -CA "$work/ca.crt" -CAkey "$work/ca.key" -CAcreateserial -days 10 -sha256 \
  -extfile "$work/idp.ext" -out "$work/idp.crt" 2>/dev/null

cat /etc/ssl/certs/ca-certificates.crt "$work/ca.crt" > "$work/ca-bundle.crt"
install -m 0644 "$work/ca.crt" "$work/idp.crt" "$work/idp.key" "$work/ca-bundle.crt" "$out/"
echo "pki: wrote ca.crt, idp.crt, idp.key and ca-bundle.crt to $out"
