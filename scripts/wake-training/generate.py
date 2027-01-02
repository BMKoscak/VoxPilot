"""
Step 1: synthetic speech for the wake phrase detector.

    python generate.py <part> <parts> [amount]      e.g. 0 2 and 1 2 in two terminals

Needs espeak-ng, the Slovenian hunspell dictionary and an English word list (apt install espeak-ng hunspell-sl wamerican),
and the Piper voices listed below, unpacked from https://github.com/k2-fsa/sherpa-onnx/releases/tag/tts-models.
"""
import sys, os, json, random, re, subprocess, glob, numpy as np, onnxruntime as ort
from functools import lru_cache
from scipy.signal import resample_poly
W, N = int(sys.argv[1]), int(sys.argv[2])
P = os.environ.get('PIPER_VOICES', 'voices') + '/vits-piper-'
SCALE = float(sys.argv[3]) if len(sys.argv) > 3 else 1
rnd = random.Random(2000 + W); np.random.seed(1000 + W)
OUT = os.environ.get('WAKE_TRAINING', 'training') + '/raw'; os.makedirs(OUT, exist_ok=True)

class Voice:
    def __init__(s, name):
        o = ort.SessionOptions(); o.intra_op_num_threads = 1; o.inter_op_num_threads = 1
        s.name = name; s.sess = ort.InferenceSession(glob.glob(P + name + '/*.onnx')[0], o)
        m = s.sess.get_modelmeta().custom_metadata_map; s.n = int(m['n_speakers']); s.rate = int(m['sample_rate'])
        s.ids = {}
        for l in open(P + name + '/tokens.txt', encoding='utf-8'):
            l = l.rstrip('\n'); k, v = l.rsplit(' ', 1); s.ids[k if k else ' '] = int(v)
        s.ids.setdefault(' ', 3)
    def say(s, ph, sid, speed):
        ids = [1, 0]
        for c in ph:
            if c in s.ids: ids += [s.ids[c], 0]
        ids.append(2)
        f = {'input': np.array([ids], np.int64), 'input_lengths': np.array([len(ids)], np.int64),
             'scales': np.array([rnd.uniform(.4, .95), 1 / speed, rnd.uniform(.5, 1.0)], np.float32)}
        if s.n > 1: f['sid'] = np.array([sid], np.int64)
        a = s.sess.run(None, f)[0].reshape(-1)
        pitch = rnd.choice([1, 1, 1, rnd.uniform(.88, 1.18)]) if s.n > 1 else rnd.uniform(.82, 1.28)
        up, down = 160, int(round(160 * s.rate / 16000 * pitch))
        a = resample_poly(a, up, down).astype(np.float32)
        return trim(a)

def trim(a):
    w = 160; n = len(a) // w
    if n < 5: return a
    e = np.sqrt((a[:n * w].reshape(n, w) ** 2).mean(1)); t = max(e.max() * .03, 1e-4)
    i = np.nonzero(e > t)[0]
    if not len(i): raise ValueError('silent')
    return a[max(0, i[0] - 1) * w: (i[-1] + 2) * w]

EN = ['en_US-libritts_r-medium'] * 12 + ['en_GB-vctk-medium'] * 4 + ['en_US-l2arctic-medium'] * 4 + ['en_US-arctic-medium'] * 2
SLAVIC = ['cs_CZ-jirka-medium', 'sk_SK-lili-medium', 'sr_RS-serbski_institut-medium', 'pl_PL-darkman-medium', 'pl_PL-gosia-medium', 'pl_PL-mc_speech-medium', 'uk_UA-ukrainian_tts-medium', 'hu_HU-anna-medium', 'ro_RO-mihai-medium', 'it_IT-paola-medium', 'es_ES-sharvard-medium']
# kept for testing, never trained on
HELD = {'en_US-libritts_r-medium': set([12, 77, 205, 431] + list(range(860, 904))), 'en_GB-vctk-medium': set(range(100, 109))}
voices = {}
def pick(names):
    n = rnd.choice(names)
    if n not in voices:
        if len(voices) >= 9: voices.pop(rnd.choice([x for x in voices if x != 'en_US-libritts_r-medium'] or list(voices)))
        voices[n] = Voice(n)
    v = voices[n]
    while True:
        sid = rnd.randrange(v.n)
        if sid not in HELD.get(n, ()): return v, sid

@lru_cache(None)
def ipa(text, lang):
    r = subprocess.run(['espeak-ng', '-v', lang, '--ipa', '-q', text], capture_output=True, text=True).stdout
    return ' '.join(r.split())

HEY = ['hˈeɪ', 'heɪ', 'hˈeɪ', 'hˈɛɪ', 'hˈɛj', 'hɛj', 'hˈej', 'ˈeɪ']
PILOT_EN = ['pˈaɪlət', 'pˈaɪlət', 'pˈaɪlət', 'pˈaɪlɪt', 'pˈaɪlɒt', 'pˈaɪlɔt', 'pˈaɪlʌt']
PILOT_SL = ['pˈajlot', 'pˈajlɔt', 'pˈajlət', 'pˈaːjlot', 'pajlˈot', 'pˈajlɔt']
PILOT_READ = ['pˈilot', 'pilˈoːt', 'pˈiːlɔt', 'pilˈɔt']
ZBUDI = ['zbˈuːdi', 'zbudˈi', 'zbudˈiː', 'zbˈudi', 'zbˈudɪ', 'zbudi', 'zbˈut', 'sbˈudi']
SE = ['sɛ', 'sˈɛ', 'se', 'sə', 'sˈe', 'sɛ']
def wake(kind):
    gap = rnd.choice([' ', ' ', ' ', ', ', ''])
    if kind == 'hey':
        if rnd.random() < .62: return pick(EN), rnd.choice(HEY[:4]) + gap + rnd.choice(PILOT_EN)
        return pick(SLAVIC if rnd.random() < .7 else EN), rnd.choice(HEY[4:7]) + gap + rnd.choice(PILOT_SL * 3 + PILOT_READ)
    if kind == 'zbudi': return pick(SLAVIC if rnd.random() < .5 else EN), rnd.choice(ZBUDI) + rnd.choice([' ', ' ', '']) + rnd.choice(SE)
    return pick(EN if rnd.random() < .75 else SLAVIC), rnd.choice(['wˈeɪk ˈʌp', 'weɪk ˈʌp', 'wˌeɪk ˈʌp', 'vˈejk ˈap', 'vˈejk ˈɛp', 'wˈɛjk ˈap'])

CMD_EN = ['open Chrome', 'close tab', 'what time is it', 'scroll down', 'search for recipes', 'volume up', 'take a screenshot', 'next song', 'open my email', 'minimize window', 'show numbers', "what's the weather", 'play music', 'lock the computer', 'set a timer']
CMD_SL = ['odpri krom', 'zapri zavihek', 'koliko je ura', 'pomakni dol', 'poišči recepte', 'povečaj glasnost', 'naredi posnetek', 'naslednja pesem', 'odpri pošto', 'pokaži številke', 'kakšno bo vreme', 'zapri okno', 'nastavi časovnik', 'odpri beležnico']
HARD_EN = ['hey', 'pilot', 'hey pirate', 'hey Violet', 'hey Paula', 'hey pal', 'a pilot', 'the pilot', 'autopilot', 'my co-pilot', 'hey Peter', 'hey Siri', 'hey Google', 'hey Jarvis', 'okay pilot program', 'hey pile it up', 'hey Milo', 'hey Eliot', 'pay the pilot', 'day pilot', 'hey bye', 'hey pie', 'hi Pilates', 'hey', 'they pilot it', 'hey, I lost it', 'hey highlight', 'hey pylon', 'may I let', 'hey Philip', 'hey, pull it', 'hey polite', 'hey toilet', 'stay quiet', 'play a lot', 'a pallet', 'hey what', 'hey buddy', 'say a lot', 'the violet',
  'wake', 'up', 'make up', 'break up', 'take a cup', 'wait up', 'woke up', 'wake', 'waking up', 'late cup', 'way up', 'shake up', 'wake him', 'wake the baby', 'pick up', 'back up', 'look up', 'stake out', 'walk up', 'cake shop', 'we cup', 'weigh up', 'wrap up', 'wait',
  'the body says', 'boo did it', 'this body', 'is buddy safe', 'goody said', 'food is set', 'moody set', 'who did it', 'zoo disease', 'it would be set', 'duty', 'beauty set', 'the budget', 'judicial']
HARD_SL = ['zgodi se', 'zbudil se je', 'zbudila se je ob sedmih', 'mudi se mi', 'zdi se mi', 'trudi se', 'ponudi se', 'čudi se', 'sodi se', 'zbudim te jutri', 'zbudi ga', 'zbudi me ob osmih', 'rodi se', 'vrti se', 'zmoti se', 'zapri se', 'zgubi se', 'tudi jaz', 'tudi ne', 'zbudite otroka', 'bodi se', 'hodi sem', 'zbirka', 'zbogom', 'budilka', 'budim se zgodaj', 'zbor', 'zelo lepo', 'hej', 'hej ti', 'hej Peter', 'hej Pavle', 'hej punca', 'hej fantje', 'pilot', 'pilot letala', 'to je pilot', 'avtopilot', 'hej kaj je', 'hej poglej', 'hej pridi', 'daj mi', 'hej Polona', 'hej palica', 'lej pilota', 'pajek', 'hej pajek', 'hej Pajo', 'vejica', 'več jih je', 'vejk', 'sedi', 'se vidi', 'vidi se', 'nudi se', 'ljudi se boji']
sl_words = [re.sub(r'/.*', '', w).strip() for w in open('/usr/share/hunspell/sl_SI.dic', encoding='utf-8', errors='ignore')][1:]
sl_words = [w for w in sl_words if re.fullmatch(r'[a-zčšž]{2,10}', w)]
SL_SMALL = 'in je se na da za v ne pa so po ki bi to tudi kot še že bo sem ob kaj kako pri ali si jaz ti mi bil bila tako zelo lahko danes jutri potem samo ker če'.split()
from pydoc_data import topics
en_text = [re.sub(r'\s+', ' ', re.sub(r"[^A-Za-z',. ]", ' ', s)).strip() for s in re.split(r'(?<=[.])\s+', ' '.join(topics.topics.values()))]
en_text = [s for s in en_text if 15 < len(s) < 110]
en_words = [w.strip() for w in open('/usr/share/dict/words') if re.fullmatch(r'[a-z]{2,9}', w.strip())]
EN_SMALL = 'the a to of and in is it you that he was for on are with as I his they be at one have this from or had by hot but some what there we can out other were all your when up use how said an each she which do their time if will way about many then them would like so these her long make thing see him two has look more day could go come did my no most who over know than call first people may down been now find any new work part take get place made where after back little only'.split()
def sentence():
    if rnd.random() < .3:
        v = pick(EN)
        r = rnd.random()
        t = rnd.choice(en_text) if r < .3 else ' '.join(rnd.choice(EN_SMALL) if rnd.random() < .6 else rnd.choice(en_words) for _ in range(rnd.randint(2, 11)))
        return v, ipa(t, 'en-us'), 'en'
    v = pick(SLAVIC if rnd.random() < .7 else EN)
    t = ' '.join(rnd.choice(SL_SMALL) if rnd.random() < .45 else rnd.choice(sl_words) for _ in range(rnd.randint(2, 9)))
    return v, ipa(t, 'sl'), 'sl'

# phrases, look-alikes and ordinary talk; the numbers are clips over all parts
PLAN = [('hey', 3700), ('zbudi', 3600), ('wake', 1000), ('mut', 2000), ('hard', 3300), ('talk', 5000)]
def mutant():
    """Almost a wake phrase, but not quite: "say pilot", "hey title", "zgodi se", "zbudi ga", "make up"."""
    k = rnd.random()
    if k < .38:
        while True:
            a, b, c = rnd.choice(['h', 'h', 'h', 's', 'd', 'k', 'm', 'p', 't', 'l', 'v', 'ð', 'ɡ']), rnd.choice(['p', 'p', 'm', 'k', 't', 'f', 'h', 'b', 'v', 'w', 'st', 'r', 's']), rnd.choice(['lət', 'lət', 'lən', 'loʊ', 'lɪŋ', 'lɑːn', 'lə', 'ləs', 'l', 't', 'ɹət', 'nət', 'lɑːtiz', 'dəl'])
            d = (a != 'h') + (b != 'p') + (c != 'lət')
            if d >= 1 and not (d == 1 and c == 'lə'): break
        return rnd.choice([EN, EN, SLAVIC]), a + rnd.choice(['ˈeɪ', 'eɪ', 'ˈiː', 'ˈaɪ', 'ˈɛj']) + ' ' + b + rnd.choice(['ˈaɪ', 'ˈaɪ', 'ˈaj', 'ˈeɪ', 'ˈiː', 'ˈɔː']) + c
    if k < .84:
        while True:
            a, b, c, d = rnd.choice(['zɡ', 'zm', 'm', 'r', 'tr', 'tʃ', 'n', 's', 'v', 'zv', 'l', 'p', 'h', 'k', 'zb', 'ʒ', 'sp', 'st', 'z', 'ɡ', 'pon', 'ob', 'bl', 'ɡr']), rnd.choice('uuuoiae'), rnd.choice(['d', 'd', 'd', 't', 'b', 'ɡ', 'n', 'ʒ', 'l', 'r', 'tʃ']), rnd.choice(['i sɛ', 'i sɛ', 'i sɛ', 'i tɛ', 'i mɛ', 'i ɡa', 'i ʃɛ', 'i jɛ', 'i nɛ', 'i', 'u sɛ', 'a sɛ', 'il sɛ', 'i s', 'im sɛ', 'i na', 'i v', 'i pa', 'i kai'])
            if not (a in ('zb', 'sp', 'bl', 'z') and b == 'u' and c in ('d', 't') and d in ('i sɛ', 'i s', 'i ʃɛ', 'i')): break
        return rnd.choice([SLAVIC, SLAVIC, EN]), a + 'ˈ' + b + c + d
    return rnd.choice([EN, EN, SLAVIC]), rnd.choice(['mˈeɪk ˈʌp', 'bɹˈeɪk ˈʌp', 'ʃˈeɪk ˈʌp', 'tˈeɪk ˈʌp', 'stˈeɪk ˈaʊt', 'wˈeɪk', 'wˈeɪk hɪm', 'wˈeɪk ɪn', 'wˈeɪt ˈʌp', 'wˈɔːk ˈʌp', 'wˈoʊk ˈʌp', 'kˈeɪk ˈʌp', 'wˈeɪk ðə', 'wˈiːk ˈʌp', 'ˈʌp', 'kˈʌp', 'vˈejk', 'mˈejk ˈap', 'ɡˈɛt ˈʌp', 'pˈɪk ˈʌp'])

index = open(f'{OUT}/index{W}.jsonl', 'w')
blob = open(f'{OUT}/audio{W}.i16', 'wb'); at = 0
def put(a):
    global at
    b = (np.clip(a / (np.abs(a).max() + 1e-6) * .9, -1, 1) * 32767).astype(np.int16); blob.write(b.tobytes()); r = [at, len(b)]; at += len(b); return r
jobs = [k for k, n in PLAN for _ in range(int(n / N * SCALE))]; rnd.shuffle(jobs)
def make(kind):
    speed = rnd.uniform(.8, 1.35)
    if kind in ('hey', 'zbudi', 'wake'):
        (v, sid), ph = wake(kind); rec = {'kind': kind, 'v': v.name, 'sid': sid, 'ph': ph, 'a': put(v.say(ph, sid, speed))}
        if rnd.random() < .45:
            sl = kind == 'zbudi' or v.name in SLAVIC
            rec['after'] = put(v.say(ipa(rnd.choice(CMD_SL if sl else CMD_EN), 'sl' if sl else 'en-us'), sid, speed))
    elif kind == 'mut':
        names, ph = mutant(); v, sid = pick(names)
        if rnd.random() < .5: ph += ' ' + (ipa(' '.join(rnd.choice(SL_SMALL) for _ in range(3)), 'sl') if rnd.random() < .5 else ipa(' '.join(rnd.choice(EN_SMALL) for _ in range(3)), 'en-us'))
        rec = {'kind': 'hard', 'v': v.name, 'sid': sid, 'ph': ph, 'a': put(v.say(ph, sid, speed))}
    elif kind == 'hard':
        if rnd.random() < .5: v, sid = pick(EN); ph = ipa(rnd.choice(HARD_EN), 'en-us')
        else: v, sid = pick(SLAVIC if rnd.random() < .7 else EN); ph = ipa(rnd.choice(HARD_SL), 'sl')
        if rnd.random() < .4: ph += ' ' + ipa(' '.join(rnd.choice(EN_SMALL) for _ in range(3)), 'en-us')
        rec = {'kind': 'hard', 'v': v.name, 'sid': sid, 'ph': ph, 'a': put(v.say(ph, sid, speed))}
    else:
        (v, sid), ph, _ = sentence(); rec = {'kind': 'talk', 'v': v.name, 'sid': sid, 'ph': ph, 'a': put(v.say(ph, sid, speed))}
    return rec
for i, kind in enumerate(jobs):
    try: rec = make(kind)
    except Exception as e: print('skipped', kind, repr(e)[:80], flush=True); continue
    index.write(json.dumps(rec) + '\n')
    if i % 200 == 0: index.flush(); blob.flush(); print(W, i, len(jobs), flush=True)
index.close(); blob.close(); print(W, 'done', flush=True)
