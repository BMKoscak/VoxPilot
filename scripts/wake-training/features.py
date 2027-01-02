"""
Step 2: puts the speech into rooms with noise and cheap microphones, and turns it into the same numbers as src/wake.js.

    python features.py <part>
"""
import json, os, sys, numpy as np, onnxruntime as ort
from scipy.signal import butter, lfilter, fftconvolve
HERE = os.path.dirname(os.path.abspath(__file__))
DATA = os.environ.get('WAKE_TRAINING', 'training')
N = 10; LEAD = 19200; TAIL = 4800; OPEN = 41600
def sess(f):
    o = ort.SessionOptions(); o.intra_op_num_threads = 1; return ort.InferenceSession(os.path.join(HERE, '../../src/wake', f), o)
mel_s, emb_s = sess('melspectrogram.onnx'), sess('embedding_model.onnx')
def normalise(x):
    x = x - x.mean(); p = np.abs(x).max(); return x * min(20, .6 / (p + 1e-9)) if p > 0 else x
def embeddings(clip):
    """-> (windows, 96); window i ends at sample 160*(76+8*i)+~240 of the padded clip"""
    x = np.concatenate([np.zeros(LEAD, np.float32), normalise(clip[:OPEN]), np.zeros(TAIL, np.float32)]).astype(np.float32) * 32767
    m = mel_s.run(None, {'input': x[None]})[0].reshape(-1, 32) / 10 + 2
    k = (len(m) - 76) // 8 + 1
    w = np.stack([m[i * 8:i * 8 + 76] for i in range(k)])[..., None].astype(np.float32)
    return emb_s.run(None, {'input_1': w})[0].reshape(k, 96)
def end_sample(i):  # of window i, in the clip (after the lead)
    return (76 + 8 * i) * 160 + 240 - LEAD

rng = np.random.default_rng(int(sys.argv[1]) if len(sys.argv) > 1 and sys.argv[1].isdigit() else 0)
babble = None
def noise(n):
    k = rng.integers(0, 5)
    w = rng.standard_normal(n + 2000)
    if k == 0: y = w
    elif k == 1: y = lfilter([1], [1, -.97], w)          # rumble
    elif k == 2:                                          # fan: coloured noise and a hum
        y = lfilter([1], [1, -.9], w); t = np.arange(len(y)) / 16000; f = rng.uniform(80, 400)
        y += y.std() * rng.uniform(.2, 1.5) * (np.sin(2 * np.pi * f * t) + .4 * np.sin(4 * np.pi * f * t))
    elif k == 3 and babble is not None:                   # other people or a TV
        y = np.zeros(len(w))
        for _ in range(rng.integers(1, 5)):
            s = rng.integers(0, len(babble) - len(w)); y += babble[s:s + len(w)]
    else:                                                 # keyboard clicks over a quiet hiss
        y = w * .05
        for _ in range(rng.integers(2, 14)):
            s = rng.integers(0, n); l = rng.integers(40, 300); y[s:s + l] += rng.standard_normal(l) * np.exp(-np.arange(l) / 50) * rng.uniform(.5, 3)
    y = y[2000:2000 + n]; return y / (y.std() + 1e-9)
def room(x):
    t60 = rng.uniform(.08, .5); l = int(16000 * t60); ir = rng.standard_normal(l) * np.exp(-6.9 * np.arange(l) / l) * rng.uniform(.03, .25); ir[0] = 1
    return fftconvolve(x, ir)[:len(x) + 800]
def mic(x):
    lo, hi = rng.uniform(60, 350), rng.uniform(3200, 7800)
    b, a = butter(1, [lo / 8000, hi / 8000], 'band'); return lfilter(b, a, x)
def scene(first, after=None, clean=False, lead=None):
    """-> clip as the app records it, and the sample where the first part ends"""
    lead = int((lead if lead is not None else rng.uniform(.05, .6)) * 16000); gap = int(rng.choice([rng.uniform(0, .1), rng.uniform(.1, .6)]) * 16000)
    x = np.zeros(lead + len(first) + (gap + len(after) if after is not None else 0) + int(rng.uniform(.1, .7) * 16000), np.float64)
    x[lead:lead + len(first)] = first; end = lead + len(first)
    if after is not None: x[end + gap:end + gap + len(after)] = after
    if not clean:
        if rng.random() < .55: x = room(x)
        if rng.random() < .6: x = mic(x)
        snr = rng.choice([40, rng.uniform(15, 35), rng.uniform(3, 15)])
        x = x + noise(len(x)) * (np.sqrt((x ** 2).mean() * 1.6) * 10 ** (-snr / 20))
    return x.astype(np.float32), end

W = int(sys.argv[1]); R = DATA + '/raw/'
audio = np.fromfile(f'{R}audio{W}.i16', np.int16).astype(np.float32) / 32768
recs = [json.loads(l) for l in open(f'{R}index{W}.jsonl') if l.endswith('}\n')]
get = lambda r: audio[r[0]:r[0] + r[1]]
talk = [get(r['a']) for r in recs if r['kind'] == 'talk']; babble = np.concatenate(talk[:600])
CLS = {'hey': 1, 'zbudi': 2, 'wake': 3}
X, Y, G = [], [], []
for n, r in enumerate(recs):
    for c in range(3 if r['kind'] in CLS else 2):
        first = get(r['a'])
        if len(first) < 2400: continue
        clip, end = scene(first, get(r['after']) if 'after' in r else None)
        e = embeddings(clip); k = len(e) - N + 1
        for i in range(k):
            t = end_sample(i + N - 1)
            if r['kind'] in CLS:
                d = (t - end) / 16000
                if -.04 <= d <= .30: y = CLS[r['kind']]
                elif d < -.35 or d > .9: y = 0
                else: continue
                if y == 0 and rng.random() > .25: continue
            else:
                y = 0
                if t > min(len(clip), OPEN) + 1600: continue
                if r['kind'] == 'talk' and rng.random() > .6: continue
            X.append(e[i:i + N].astype(np.float16).reshape(-1)); Y.append(y); G.append(n * 2 + W)
    if n % 500 == 0: print(W, n, len(recs), len(X), flush=True)
np.savez(f'{DATA}/feat{W}.npz', X=np.array(X), Y=np.array(Y, np.int8), G=np.array(G)); print('done', len(X), np.bincount(Y))
