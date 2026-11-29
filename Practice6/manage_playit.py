"""Manage only the Vzihk practice-6 UDP tunnel. Agent key is never printed."""
from pathlib import Path
import json
import sys
import tomllib
import urllib.request
import urllib.error

support = Path.home() / 'Library/Application Support/VzihkNetwork'
secret = tomllib.loads((support/'playit.toml').read_text())['secret_key']

def call(path, payload):
    request = urllib.request.Request('https://api.playit.gg'+path,
        data=json.dumps(payload).encode(), method='POST',
        headers={'Authorization':'Agent-Key '+secret,'Content-Type':'application/json'})
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            result = json.load(response)
    except urllib.error.HTTPError as error:
        result = json.loads(error.read())
    if result.get('status') != 'success':
        raise RuntimeError('playit API rejected request: '+json.dumps(result))
    return result['data']

data = call('/agents/rundata', {})
agent_id = data['agent_id']
print('Agent:', agent_id)
print('Existing tunnel count:',len(data.get('tunnels',[])))
if '--create' in sys.argv:
    found = [t for t in data.get('tunnels',[]) if t.get('name') == 'Vzihk-Practice6-UDP']
    if found:
        print('Existing Vzihk tunnel reused; no duplicate created.')
    else:
        created = call('/tunnels/create', {
            'name':'Vzihk-Practice6-UDP', 'tunnel_type':None,
            'tunnel_description':'Custom Unity moped racing game Vzihk. Encrypted UDP with X25519 and AES-256-GCM, port 11004. Educational multiplayer practice.',
            'port_type':'udp', 'port_count':1,
            'origin':{'type':'agent','data':{'agent_id':agent_id,'local_ip':'127.0.0.1','local_port':11004}},
            'enabled':True, 'alloc':{'type':'region','details':{'region':'global'}},
            'firewall_id':None, 'proxy_protocol':None})
        print('Created tunnel:', created['id'])
    data = call('/agents/rundata', {})
for tunnel in data.get('tunnels',[]):
    print(json.dumps({key:tunnel.get(key) for key in ['id','name','display_address','assigned_domain','port','port_type','disabled_reason'] if key in tunnel}))
state = support/'agent-public-state.json'
state.write_text(json.dumps(data, indent=2))
state.chmod(0o600)
