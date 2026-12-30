# Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
# Tokenizes C# enough to find string literals, their holes and '+' concatenations.
import re
def lex(src):
    """yields (kind,start,end): 'str' literal, 'com' comment, 'chr'"""
    i,n=0,len(src)
    out=[]
    while i<n:
        c=src[i]
        if src.startswith('//',i):
            j=src.find('\n',i); j=n if j<0 else j; i=j; continue
        if src.startswith('/*',i):
            j=src.find('*/',i+2); i=n if j<0 else j+2; continue
        if c=="'":
            m=re.compile(r"'(\\.[^']*|[^'\\\n])'").match(src,i)
            i=m.end() if m else i+1; continue
        m=re.compile(r'\$@"|@\$"|\$"|@"|"""|"').match(src,i)
        if m:
            j=end_of(src,i)
            out.append((i,j)); i=j; continue
        i+=1
    return out
def end_of(src,i):
    interp=False; verb=False
    while src[i] in '$@':
        interp|=src[i]=='$'; verb|=src[i]=='@'; i+=1
    if src.startswith('"""',i): return src.index('"""',i+3)+3
    i+=1
    depth=0
    while True:
        c=src[i]
        if depth==0:
            if c=='\\' and not verb: i+=2; continue
            if c=='"':
                if verb and src[i+1:i+2]=='"': i+=2; continue
                return i+1
            if interp and c=='{':
                if src[i+1]=='{': i+=2; continue
                depth=1
            i+=1
        else:
            if c=='"' or c in '$@' and re.compile(r'[$@]+"').match(src,i): i=end_of(src,i); continue
            if c=="'":
                i+=1
                while src[i]!="'": i+=2 if src[i]=='\\' else 1
            elif c in '{([': depth+=1
            elif c in '})]': depth-=1
            i+=1
def parts(lit):
    """-> list of ('t',text) / ('h',expr,fmt)"""
    interp=False; verb=False; i=0
    while lit[i] in '$@':
        interp|=lit[i]=='$'; verb|=lit[i]=='@'; i+=1
    assert not lit.startswith('"""',i)
    body=lit[i+1:-1]; res=[]; text=''; i=0
    esc={'n':'\n','t':'\t','r':'\r','"':'"','\\':'\\',"'":"'",'0':'\0'}
    while i<len(body):
        c=body[i]
        if c=='\\' and not verb:
            if body[i+1]=='u': text+=chr(int(body[i+2:i+6],16)); i+=6; continue
            text+=esc[body[i+1]]; i+=2; continue
        if c=='"' and verb: text+='"'; i+=2; continue
        if interp and c in '{}' and body[i+1:i+2]==c: text+=c; i+=2; continue
        if interp and c=='{':
            d=1; j=i+1; colon=None; q=0
            while d:
                ch=body[j]
                if ch=='"' or ch in '$@' and re.compile(r'[$@]+"').match(body,j): j=end_of(body,j); continue
                if ch in '{([': d+=1
                elif ch in '})]': d-=1
                elif ch=='?' and body[j+1:j+2] not in ('.','?','[') and body[j-1]!='?': q+=1
                elif ch==':' and d==1:
                    if q: q-=1
                    elif colon is None: colon=j
                j+=1
            inner_end=j-1
            expr=body[i+1:colon if colon is not None else inner_end]
            fmt=body[colon+1:inner_end] if colon is not None else None
            if text: res.append(('t',text)); text=''
            res.append(('h',expr,fmt)); i=j; continue
        text+=c; i+=1
    if text: res.append(('t',text))
    return res
def chains(src):
    """literals joined by '+': list of (start,end,[literals])"""
    lits=lex(src); res=[]; k=0
    def gap(a,b):
        g=re.sub(r'//[^\n]*','',src[a:b])
        return re.fullmatch(r'\s*\+\s*',g) is not None
    while k<len(lits):
        s,e=lits[k]; group=[src[s:e]]
        while k+1<len(lits) and gap(e,lits[k+1][0]):
            k+=1; e=lits[k][1]; group.append(src[lits[k][0]:e])
        res.append((s,e,group)); k+=1
    return res
