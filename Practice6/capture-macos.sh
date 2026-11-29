#!/bin/bash
set -euo pipefail
practice_root="$(cd "$(dirname "$0")" && pwd)"
output_dir="${1:-$practice_root/../docs/evidence}"
mkdir -p "$output_dir"
dotnet build "$practice_root/checks/SecurityChecks.csproj" --disable-build-servers
# macOS asks the owner locally; no password is stored or passed to the program.
sudo -v
capture_pid=""
cleanup() { if [[ -n "$capture_pid" ]]; then sudo kill -INT "$capture_pid" 2>/dev/null || true; wait "$capture_pid" 2>/dev/null || true; fi; }
trap cleanup EXIT INT TERM
for mode in plaintext encrypted; do
    sudo /usr/sbin/tcpdump -U -i lo0 -w "$output_dir/$mode.pcap" 'udp port 11006' &
    capture_pid=$!
    sleep 1
    if [[ "$mode" == plaintext ]]; then
        dotnet run --no-build --project "$practice_root/checks/SecurityChecks.csproj" -- --demo --plaintext --output "$output_dir"
    else
        dotnet run --no-build --project "$practice_root/checks/SecurityChecks.csproj" -- --demo --output "$output_dir"
    fi
    cleanup
    capture_pid=""
done
printf 'Captures saved to: %s\nOpen plaintext.pcap and encrypted.pcap in Wireshark.\n' "$output_dir"
