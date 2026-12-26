#!/bin/sh
# Entrypoint image cadgit: migrate (idempotent) roi moi mo cong.
# Co tham so thi chay lenh do thay cho server.
set -eu

# Bi mat co the dua bang tep: DB_PASSWORD_FILE, SESSION_SECRET_FILE.
if [ -n "${DB_PASSWORD_FILE:-}" ]; then
  DB_PASSWORD="$(cat "$DB_PASSWORD_FILE")"
  export DB_PASSWORD
fi
if [ -n "${SESSION_SECRET_FILE:-}" ]; then
  SESSION_SECRET="$(cat "$SESSION_SECRET_FILE")"
  export SESSION_SECRET
fi

if [ "$#" -gt 0 ]; then
  exec "$@"
fi

echo "cadgit: chay migration..."
node server/dist/migrate.js

echo "cadgit: khoi dong server..."
exec node server/dist/index.js
