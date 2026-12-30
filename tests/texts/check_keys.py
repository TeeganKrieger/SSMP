# Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
# Every key the code asks for exists, no key is unused, and code and file agree on the placeholders.
import re,json,sys,glob,os
from lex import lex,parts
W=sys.argv[1] if len(sys.argv)>1 else os.path.join(os.path.dirname(os.path.abspath(__file__)),'..','..')
texts={}
def walk(d,p=''):
    for k,v in d.items():
        walk(v,p+k+'.') if isinstance(v,dict) else texts.__setitem__(p+k,v)
walk(json.load(open(W+'/SSMP/Resource/texts.json')))
ph=lambda t:set(re.findall(r'\{([A-Za-z][A-Za-z0-9]*)\}',t))
files=[f for d in ('SSMP','SSMPServer') for f in glob.glob(f'{W}/{d}/**/*.cs',recursive=True) if '/obj/' not in f and '/bin/' not in f and True]
exact={};patterns=[];bad=[]
for f in files:
    src=open(f,encoding='utf-8-sig').read()
    lits={s:(s,e) for s,e in lex(src)}
    # any literal that is a key or a key with holes counts as a use
    for s,e in lits.values():
        try: p=parts(src[s:e])
        except Exception: continue
        text=''.join(x[1] if x[0]=='t' else '\0' for x in p)
        if text in texts: exact.setdefault(text,[]).append((f,s,src))
        elif '.' in text and re.match(r'^[a-z_]+\.[a-z_A-Z0-9.\0]*$',text):
            if text.endswith('.json'): continue
            if any(k.startswith(text+'.') for k in texts): continue
            if '\0' in text or text.endswith(('.','_')):
                patterns.append((re.compile('^'+re.escape(text).replace('\\\x00','.*').replace('\x00','.*')+('.*' if text.endswith(('.','_')) else '')+'$'),f,text))
            elif text.split('.')[0] in {k.split('.')[0] for k in texts}: bad.append(f'{os.path.relpath(f,W)}: key "{text}" is not in texts.json')
used=set(exact)
for rx,f,text in patterns:
    hit=[k for k in texts if rx.match(k)]
    if not hit: bad.append(f'{os.path.relpath(f,W)}: no key fits "{text}"'.replace('\0','{..}'))
    used.update(hit)
# tables: Texts.Table("section", "a", "b") uses section.a, section.b
for f in files:
    src=open(f,encoding='utf-8-sig').read()
    for m in re.finditer(r'Texts\.Table\(\s*"([^"]+)",(.*?)\);',src,re.S):
        for k in re.findall(r'"([^"]+)"',m[2]):
            key=m[1]+'.'+k
            if key not in texts: bad.append(f'table key {key} missing')
            used.add(key)
# placeholders of the calls that name the key outright
for key,uses in exact.items():
    for f,s,src in uses:
        if not src[:s].rstrip().endswith('Texts.Get('): continue
        depth=1;i=s;ends=dict(lex(src))
        while depth:
            if i in ends: i=ends[i]; continue
            depth+={'(':1,')':-1}.get(src[i],0); i+=1
        call=src[s:i]
        names=set();depth=0;i=0;inner=call[len(key)+2:];ends=dict(lex(inner))
        while i<len(inner):
            if inner[i]=='(':
                m=re.compile(r'\(\s*"([A-Za-z][A-Za-z0-9]*)",').match(inner,i)
                if depth==0 and m: names.add(m[1])
                depth+=1
            elif inner[i]==')': depth-=1
            i=ends.get(i,i+1)
        missing=ph(texts[key])-names
        extra=names-ph(texts[key])
        if missing: bad.append(f'{os.path.relpath(f,W)}: {key} needs {missing}, the code does not give it')
        if extra: bad.append(f'{os.path.relpath(f,W)}: {key}: code gives {extra}, the text has no place for it')
# the web page: data-text and data-label in the HTML, t('..') and keys handed to functions in the scripts. Keys without
# "web_page."; a literal that ends with _ or a point, or a template with a hole, stands for all keys that start so
page={k[len('web_page.'):]:v for k,v in texts.items() if k.startswith('web_page.')}
html=open(W+'/SSMPServer/Web/Page/index.html',encoding='utf-8').read()
for k in re.findall(r'data-(?:text|label)="([^"]*)"',html):
    if k in page: used.add('web_page.'+k)
    else: bad.append(f'index.html: no text "{k}"')
for key,inner in re.findall(r'data-text="([^"]+)">((?:<code data-ph="[^"]+">[^<]*</code>)*)<',html):
    have=set(re.findall(r'data-ph="([^"]+)"',inner))
    if have!=ph(page.get(key,'')): bad.append(f'index.html: {key}: placeholders {ph(page.get(key,""))}, the page has {have}')
heads={k.split('.')[0] for k in page}
for name in ('app.js','map.js','pad.js'):
    js=open(f'{W}/SSMPServer/Web/Page/{name}',encoding='utf-8').read()
    for lit in re.findall(r"'([a-z]+\.[a-z_]+)'",js)+re.findall(r'`([a-z]+\.[^`]*)`',js):
        if lit.split('.')[0] not in heads: continue
        rx='^'+re.sub(r'\\\$\\\{[^}]*\\\}','.*',re.escape(lit))+('.*$' if lit.endswith(('_','.')) else '$')
        hit=[k for k in page if re.match(rx,k)]
        if not hit: bad.append(f'{name}: no text "{lit}"')
        used.update('web_page.'+k for k in hit)
    # words looked up by a computed key: action('x.y') also uses x.y_label, lastPlayed and deadWord take a section
    for lit in re.findall(r"action\([^)]*?'([a-z]+\.[a-z_]+)'",js): used.add(f'web_page.{lit}_label')
    for k in re.findall(r"'(players\.[a-z_]+)' : '(players\.[a-z_]+)'",js): used.update(f'web_page.{x}_label' for x in k)
    for section in re.findall(r"(?:deadWord|lastPlayed)\([a-z.]+, '(\w+)'\)",js):
        for tail in ('dead','dead_for_good','last_played_by','last_played_by_nobody'):
            if f'{section}.{tail}' in page: used.add(f'web_page.{section}.{tail}')
    for m in re.finditer(r"\bt\('([a-z]+\.[a-z_]+)'(\)|, \{([^{}]*(?:\{[^{}]*\}[^{}]*)?)\}\))",js):
        key,given=m[1],m[3]
        if key not in page or key.endswith('_') or js[m.end():m.end()+7]=='.split(': continue
        names=set()
        if given is not None:
            flat=given
            while re.search(r'\([^()]*\)',flat): flat=re.sub(r'\([^()]*\)','',flat)
            names={p.split(':')[0].strip() for p in flat.split(',') if p.strip()}
        if ph(page[key])-names: bad.append(f'{name}: {key} needs {ph(page[key])-names}')
        if names-ph(page[key]) and key.split('.')[0]!='footer': bad.append(f'{name}: {key}: gives {names-ph(page[key])}, no place for it')
# names of the areas of the map
cs=open(W+'/SSMPServer/Web/SketchMap.cs',encoding='utf-8-sig').read()
for a in re.findall(r'\["\w+"\] = "(\w+)"',cs)+re.findall(r'\("\w+", "(\w+)", new SketchPlace',cs):
    if 'map_areas.'+a not in texts: bad.append(f'SketchMap.cs: no area "{a}"')
    used.add('map_areas.'+a)
# a brace that is no placeholder would be shown as it stands
for k,v in texts.items():
    if re.search(r'[{}]',re.sub(r'\{[A-Za-z][A-Za-z0-9]*\}','',v)): bad.append(f'{k}: braces that are no placeholder (letters and digits only): {v!r}')
for k in sorted(set(texts)-used): bad.append(f'unused key {k}: {texts[k]!r}')
print('\n'.join(bad))
print(f'{len(texts)} keys, {len(bad)} faults')
sys.exit(1 if bad else 0)
