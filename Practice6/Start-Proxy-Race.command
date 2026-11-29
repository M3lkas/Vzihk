#!/bin/bash
set -euo pipefail
practice_root="$(cd "$(dirname "$0")" && pwd)"
support="$HOME/Library/Application Support/VzihkNetwork"
own_agent=""
cleanup() { if [[ -n "$own_agent" ]]; then kill "$own_agent" 2>/dev/null || true; fi; }
trap cleanup EXIT
if [[ ! -x "$support/bin/playitd" || ! -f "$support/playit.toml" ]]; then
    echo 'playit is not set up on this Mac. See docs/Playit_Setup.md.'
    read -r -p 'Press Enter to close.'
    exit 1
fi
running=false
for socket_file in "$support/playit.sock" /private/tmp/vzihk-pr6-private/playit-active.sock; do
    state_text="$("$support/bin/playit" --socket-path "$socket_file" status 2>/dev/null || true)"
    if [[ "$state_text" == *'Phase: running'* ]]; then running=true; break; fi
done
if [[ "$running" == false ]]; then
    "$support/bin/playitd" --secret-path "$support/playit.toml" --socket-path "$support/playit.sock" --log-path "$support/agent.log" >/dev/null 2>&1 &
    own_agent=$!
fi
echo 'VZIHK: encrypted race through the free playit.gg UDP proxy'
echo 'Public server: woody-tinwork.tun.ply.gg'
echo 'Public port:   25841'
echo 'In the game choose CONNECT (the server is started by this window).'
echo 'The origin listens only on 127.0.0.1:11004. Keep this window open.'
echo 'Ctrl+C stops the race. Maximum run time is one hour; then restart this file.'
dotnet run --project "$practice_root/checks/SecurityChecks.csproj" -- --serve --port 11004 --seconds 3600
