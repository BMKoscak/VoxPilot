"""
Step 3: trains the classifier and writes src/wake/phrases.json.

    python train.py
"""
import base64, glob, json, os, time, numpy as np
Z=[np.load(f) for f in sorted(glob.glob(os.environ.get('WAKE_TRAINING', 'training') + '/feat*.npz'))]
X=np.concatenate([z['X'] for z in Z]); Y=np.concatenate([z['Y'] for z in Z]).astype(int); G=np.concatenate([z['G'] for z in Z])
rng=np.random.default_rng(1)
val=(G%10)==7; tr=np.nonzero(~val)[0]; va=np.nonzero(val)[0]
s=rng.choice(tr,min(len(tr),40000),replace=False); mu=X[s].astype(np.float32).mean(0); sd=X[s].astype(np.float32).std(0)+1e-3
H=[256,96]; EP=16
dims=[X.shape[1]]+H+[4]
W=[(rng.standard_normal((a,b))*np.sqrt(2/a)).astype(np.float32) for a,b in zip(dims,dims[1:])]; B=[np.zeros(b,np.float32) for b in dims[1:]]
P=W+B; m=[np.zeros_like(p) for p in P]; v=[np.zeros_like(p) for p in P]
def fwd(x,drop=0):
    A=[x]; K=[]
    for i in range(len(W)):
        z=A[-1]@W[i]+B[i]
        if i<len(W)-1:
            z=np.maximum(z,0)
            k=(rng.random(z.shape)>=drop).astype(np.float32)/(1-drop) if drop else None
            if drop: z=z*k
            K.append(k)
        A.append(z)
    return A,K
def soft(z): z=z-z.max(1,keepdims=True); e=np.exp(z); return e/e.sum(1,keepdims=True)
cnt=np.bincount(Y[tr],minlength=4); w=np.array([1.0,1,1,1],np.float32); w[1:]=2; print('counts',cnt,'weights',w,flush=True)
bs=512; step=0; total=EP*(len(tr)//bs)
for ep in range(EP):
    perm=rng.permutation(tr); ls=0;t0=time.time()
    for b in range(0,len(perm)-bs,bs):
        i=np.sort(perm[b:b+bs]); x=(X[i].astype(np.float32)-mu)/sd; x=np.clip(x,-6,6); x+=rng.standard_normal(x.shape).astype(np.float32)*.15
        y=Y[i]; A,K=fwd(x,.3); p=soft(A[-1]); sw=w[y]
        # negatives that are already easy count less, so training concentrates on look-alikes
        pt=p[np.arange(bs),y]; sw=sw*(1-pt)**.5
        t=np.full_like(p,.01/3); t[np.arange(bs),y]=.99; ls+=-(np.log(pt+1e-9)*sw).mean()
        g=(p-t)*sw[:,None]/bs; gw=[None]*len(W); gb=[None]*len(W)
        for l in range(len(W)-1,-1,-1):
            gw[l]=A[l].T@g+1e-4*W[l]; gb[l]=g.sum(0)
            if l: g=(g@W[l].T)*(A[l]>0)*K[l-1]
        step+=1; lr=1.2e-3*min(1,step/300)*.5*(1+np.cos(np.pi*step/total))+1e-6
        for k,gg in enumerate(gw+gb):
            m[k]=.9*m[k]+.1*gg; v[k]=.999*v[k]+.001*gg*gg; P[k]-=(lr*(m[k]/(1-.9**step))/(np.sqrt(v[k]/(1-.999**step))+1e-8)).astype(np.float32)
    if ep%3==2 or ep==EP-1:
        q=soft(fwd(np.clip((X[va].astype(np.float32)-mu)/sd,-6,6))[0][-1]); yv=Y[va]
        out=[f'{c}: rec@.5 {(q[yv==c,c]>.5).mean():.3f} @.8 {(q[yv==c,c]>.8).mean():.3f}' for c in (1,2,3)]
        print(ep,round(ls/(len(perm)//bs),4),out,'neg windows >.5 %.4f >.8 %.5f'%((q[yv==0,1:].max(1)>.5).mean(),(q[yv==0,1:].max(1)>.8).mean()),round(time.time()-t0),'s',flush=True)

b = lambda a: base64.b64encode(np.ascontiguousarray(a, np.float32).tobytes()).decode()
# Thresholds were chosen on speakers that are not in the training data: relaxed for short phrases, strict inside longer talk.
net = {'phrases': ['hey pilot', 'zbudi se', 'wake up'], 'relaxed': [.42, .74, .4], 'strict': [.72, .87, .6], 'frames': 10, 'mean': b(mu), 'scale': b(sd),
       'layers': [{'inputs': w.shape[0], 'outputs': w.shape[1], 'weights': b(w), 'bias': b(c)} for w, c in zip(W, B)]}
with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), '../../src/wake/phrases.json'), 'w') as f: f.write(json.dumps(net, indent=1) + '\n')
