from pathlib import Path
import subprocess
import json

root = Path(__file__).resolve().parent
evidence = root / 'docs/evidence'
evidence.mkdir(parents=True, exist_ok=True)
project = root / 'checks/SecurityChecks.csproj'
commands = [
    ('security-checks.txt', ['dotnet', 'run', '--project', str(project), '--disable-build-servers']),
    ('plaintext-console.txt', ['dotnet', 'run', '--no-build', '--project', str(project), '--', '--demo', '--plaintext', '--output', str(evidence)]),
    ('encrypted-console.txt', ['dotnet', 'run', '--no-build', '--project', str(project), '--', '--demo', '--output', str(evidence)]),
]
for name, command in commands:
    result = subprocess.run(command, capture_output=True, text=True, timeout=90)
    (evidence/name).write_text(result.stdout + result.stderr)
    if result.returncode:
        raise SystemExit(result.stdout + result.stderr)
    print(name + ': PASS', flush=True)
before = json.loads((evidence/'plaintext-datagrams.json').read_text())
after = json.loads((evidence/'encrypted-datagrams.json').read_text())
assert any(p['contains_marker'] for p in before)
assert after and all(not p['contains_marker'] for p in after)
encrypted = [bytes.fromhex(p['hex']) for p in after if p['direction']=='send' and bytes.fromhex(p['hex'])[3]==11]
assert len(encrypted) >= 5
assert len({p[22:34] for p in encrypted}) == len(encrypted)
summary = ('Actual socket datagrams, not an OS/Wireshark capture.\n'
           f'Plaintext datagrams: {len(before)}; marker visible.\n'
           f'Encrypted datagrams: {len(after)}; marker absent in every packet.\n'
           f'Unique outgoing encrypted nonces: {len(encrypted)}/{len(encrypted)}.\n')
(evidence/'datagram-comparison.txt').write_text(summary)
print(summary, end='')
