import sys,json,gzip,collections
from pathlib import Path
R=Path(sys.argv[1]); out=Path(sys.argv[2])
def rd(h):
    k,b=(R/'objects'/h[:2]/(h[2:]+'.json')).read_bytes().split(b'\n',1); return k.decode(),b.decode()
h=(R/'refs/heads/main').read_text().strip()
chain=[]
while h:
    k,b=rd(h); c=json.loads(b); chain.append((h,len(b),c.get('message'),c['tree'],len(c['parents']))); h=c['parents'][0] if c['parents'] else None
for c in chain: print(c)
root=chain[-1]
k,b=rd(root[3]); n=0; cnt=collections.Counter(); types=collections.Counter(); tot=0
f=gzip.GzipFile(str(out),'wb',9,mtime=0)
w=lambda o:f.write((json.dumps(o,separators=(',',':'),ensure_ascii=False)+'\n').encode())
w({'root':root[3],'source':'OpenStreetMap contributors, ODbL'})
for key,lh in json.loads(b)['layers']:
    _,lb=rd(lh); L=json.loads(lb); w({'layer':key,'name':L['name'],'props':L['props']})
    for bk,bh in L['buckets']:
        for oid,blob in json.loads(rd(bh)[1])['objects']:
            _,body=rd(blob); w([oid,body]); n+=1; cnt[key]+=1; tot+=len(body); types[json.loads(body)['type']]+=1
f.close(); print(n,tot/n,out.stat().st_size,types,cnt.most_common(6),len(cnt))
