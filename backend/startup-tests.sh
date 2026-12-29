#!/usr/bin/env bash
# Draait alle tests en stuurt alleen een Telegram-bericht als er iets faalt of overgeslagen wordt.
set -uo pipefail

log=$(mktemp)
# Zonder Telegram-variabelen voor de tests zelf: nagebootste fouten mogen niemand wakker maken.
env -u TELEGRAM_BOT_TOKEN -u TELEGRAM_CHAT_ID \
  timeout 900 dotnet test ParkingGent.Api.Tests/ParkingGent.Api.Tests.csproj --no-restore \
  --logger "console;verbosity=normal" 2>&1 | tee "$log"
status=${PIPESTATUS[0]}

# Overgeslagen tests met hun reden, en mislukte tests met hun foutmelding.
details=$(awk '
  /\[SKIP\]$/ { getline reason; sub(/^(\[xUnit[^]]*\])? +/, "", reason); name=$0; sub(/.*\] +/, "", name); sub(/ \[SKIP\]$/, "", name); print "⏭ " name "\n   " reason; next }
  /^  Failed / { print "❌ " substr($0, 10); next }
  /^  Error Message:/ { show=5; next }
  /^  Stack Trace:/ { show=0; next }
  show > 0 { print substr($0, 1, 200); show-- }
' "$log")
summary=$(grep -E '^ *(Total tests|Passed|Failed|Skipped):' "$log" | tr -s ' ' | tr '\n' ' ')

if [ -z "$summary" ]; then
  report="Tests konden niet draaien (exitcode $status).
$(grep -E 'error|Error' "$log" | head -20)
$(tail -5 "$log")"
elif [ "$status" -ne 0 ] || [ -n "$details" ]; then
  report="$summary
$details"
else
  echo "Alle tests geslaagd; geen melding nodig."
  exit 0
fi

if [ -z "${TELEGRAM_BOT_TOKEN:-}" ] || [ -z "${TELEGRAM_CHAT_ID:-}" ]; then
  echo "TELEGRAM_BOT_TOKEN of TELEGRAM_CHAT_ID ontbreekt; het testrapport is niet verstuurd."
  exit "$status"
fi

text="🧪 ParkingGent opstarttests
$report"
code=$(curl -sS -o /dev/null -w '%{http_code}' --max-time 20 \
  "https://api.telegram.org/bot${TELEGRAM_BOT_TOKEN}/sendMessage" \
  --data-urlencode "chat_id=${TELEGRAM_CHAT_ID}" \
  --data-urlencode "text=${text:0:4000}")
echo "Testrapport naar Telegram: HTTP $code"
exit "$status"
