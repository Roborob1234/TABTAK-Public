#!/usr/bin/env bash
# Makes the built-in TAK Server account for TABTAK (v0.9.20) from an enrolled client certificate.
#   tools/tak/make-builtin.sh <client.p12> <client p12 password> <server-ca.cer|pem> <out-dir>
# Writes <out-dir>/tabtak-tak-ca.cer (the server CA) and <out-dir>/tabtak-tak.p12 (key + certificate + server CA, password "tabtak", legacy 3DES/SHA1 so .NET 4.8
# reads it). Put it in src/Resources/ (and edit tabtak-tak.txt there) for a release, or beside TABTAK.exe to
# replace the built-in account without a release. The account name is the certificate's CN.
# Get the client .p12 by connecting TABTAK once with the account (it keeps it in %LOCALAPPDATA%\TABTAK\takserver).
set -euo pipefail
P12="$1"; PASS="$2"; CA="$3"; OUT="$(mkdir -p "$4" && cd "$4" && pwd)"; T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
openssl pkcs12 -in "$P12" -passin "pass:$PASS" -nodes -out "$T/all.pem" 2>/dev/null || openssl pkcs12 -legacy -in "$P12" -passin "pass:$PASS" -nodes -out "$T/all.pem"
openssl pkey -in "$T/all.pem" -out "$T/key.pem"
openssl x509 -in "$T/all.pem" -out "$T/cert.pem"
openssl x509 -in "$CA" -inform "$(head -c 10 "$CA" | grep -q -- '-----' && echo pem || echo der)" -out "$T/ca.pem"
openssl verify -CAfile "$T/ca.pem" "$T/cert.pem"
openssl pkcs12 -export -inkey "$T/key.pem" -in "$T/cert.pem" -certfile "$T/ca.pem" -passout pass:tabtak \
  -certpbe PBE-SHA1-3DES -keypbe PBE-SHA1-3DES -macalg sha1 -out "$OUT/tabtak-tak.p12"
openssl x509 -in "$T/cert.pem" -noout -subject -enddate
openssl x509 -in "$T/ca.pem" -outform der -out "$OUT/tabtak-tak-ca.cer"
echo "wrote $OUT/tabtak-tak.p12 and tabtak-tak-ca.cer"
