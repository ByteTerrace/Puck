import json,glob,re
seen=set()
for f in glob.glob('/home/deck/.claude/projects/*/*.jsonl'):
  for l in open(f):
    if 'puckc' not in l: continue
    try:d=json.loads(l)
    except: continue
    c=(d.get('message') or {}).get('content')
    if not isinstance(c,list): continue
    for b in c:
      if b.get('type')=='tool_use' and b['name']=='Bash':
        s=b['input'].get('command','')
        if re.search(r'consoletrials|console-trials|losstrials|nettrials|systemtrials|puckc (link|states|check --web|check --each|seed)|src/drawn|puck-channel',s) and s not in seen:
          seen.add(s);print(d.get('timestamp'),f[-14:-6],'\n',s[:1500],'\n---')
