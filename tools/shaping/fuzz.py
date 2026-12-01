import random
random.seed(42)
cons=[chr(c) for c in range(0x1780,0x17A3)]
indep=[chr(c) for c in range(0x17A3,0x17B4)]
vpre=['េ','ែ','ៃ']; vblw=['ុ','ូ','ួ']; vabv=['ិ','ី','ឹ','ឺ','ើ']
vpst=['ា','ឿ','ៀ','ោ','ៅ']; xg=['ំ','់','៍','៎','៏','័','៑','៓','៝']
yg=['ះ','ៈ']; rob=['៉','៊','៌']; coeng='្'
def syl():
    s=random.choice(cons) if random.random()<0.93 else random.choice(indep)
    if random.random()<0.15: s+=random.choice(rob)
    for _ in range(random.choice([0,0,1,1,1,2])):
        s+=coeng+(random.choice(cons) if random.random()>0.25 else 'រ')
    r=random.random()
    if r<0.2: s+=random.choice(vpre)
    elif r<0.35: s+=random.choice(vblw)
    elif r<0.55: s+=random.choice(vabv)
    elif r<0.75: s+=random.choice(vpst)
    if random.random()<0.25: s+=random.choice(xg)
    if random.random()<0.15: s+=random.choice(yg)
    return s
lines=[]
for i in range(1500):
    lines.append(''.join(syl() for _ in range(random.randint(1,4))))
allk=[chr(c) for c in range(0x1780,0x17DE)]+['‌','‍',' ']
for i in range(500):  # random junk: broken clusters, odd orderings
    lines.append(''.join(random.choice(allk) for _ in range(random.randint(1,6))))
open(__import__('sys').argv[1] if len(__import__('sys').argv)>1 else 'fuzz.txt','w').write('\n'.join(lines)+'\n')
