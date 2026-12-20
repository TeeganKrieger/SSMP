#!/usr/bin/env python3
"""Writes the class table (docs/design/save-field-classes.json, save-item-classes.csv) into SSMP/Resource/save-data.json.

Usage: apply_class_table.py <save-data.json> <design-dir>
* every playerData entry gets "Class" (world|personal), "Merge" (world only) and "StoryBundle" (only when true);
* PlayerData fields of the game that the mapping lacked are appended; world rows get Sync true (the sync decision is
  taken from the class when the mapping is loaded anyway, see SaveDataMapping.ApplyClassPolicy), personal rows keep false;
* persistent bool/int items get "Class" (and "StoryBundle" for the black thread items), geo rocks stay personal.
Idempotent; the file keeps its BOM and 2 space indentation.
"""
import csv, json, sys

save_json, design = sys.argv[1:3]
raw = open(save_json, encoding='utf-8').read()
bom = raw.startswith('\ufeff')
sd = json.loads(raw.lstrip('\ufeff'))
rows = json.load(open(design + '/save-field-classes.json'))['playerData']
VARTYPE = {'bool': 'System.Boolean', 'int': 'System.Int32', 'float': 'System.Single', 'string': 'System.String'}

for r in rows:
    p = sd['playerData'].get(r['name'])
    if p is None:
        p = {'Sync': False, 'SyncType': 'Player', 'IgnoreSceneHost': True,
             'VarType': VARTYPE.get(r['type'], 'System.Byte[]'), 'Additive': False}
        sd['playerData'][r['name']] = p
    p['Class'] = r['class']
    if r['class'] == 'world': p['Sync'] = True   # the loader derives it from the class anyway; keeps the file honest
    if r['merge']: p['Merge'] = r['merge']
    else: p.pop('Merge', None)
    if r['storyBundle']: p['StoryBundle'] = True
    else: p.pop('StoryBundle', None)

cls = {}
for row in csv.DictReader(open(design + '/save-item-classes.csv')):
    cls[(row['kind'], row['scene'], row['id'])] = (row['class'], row['category'])
for key, kind in (('persistentBoolItems', 'bool'), ('persistentIntItems', 'int')):
    for e in sd[key]:
        c, cat = cls[(kind, e['Key']['sceneName'], e['Key']['id'])]
        e['Value']['Class'] = c
        if cat == 'black_thread': e['Value']['StoryBundle'] = True

text = json.dumps(sd, indent=2, ensure_ascii=False) + ('\n' if raw.endswith('\n') else '')
open(save_json, 'w', encoding='utf-8', newline='').write(('\ufeff' if bom else '') + text)
print(len(sd['playerData']), 'playerData entries')
