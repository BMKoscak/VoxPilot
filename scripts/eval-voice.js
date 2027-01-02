// Measures recognition on synthetic speech: commands in English and Slovenian, the wake phrase, and ordinary talk that
// must not wake VoxPilot. Needs internet once (test voices and models); everything is cached in data/eval.
//   node scripts/eval-voice.js                            the wake phrase
//   node scripts/eval-voice.js whisper-base parakeet-v3   also compare speech models
// What a command finally does, including corrections, is measured by tests/VoxPilot.Tests/VoiceEval.cs.
import fs from 'node:fs/promises';
import path from 'node:path';
import { WakeDetector } from '../src/wake.js';
import { Whisper } from '../src/whisper.js';
import { Parakeet } from '../src/parakeet.js';
import { preprocessPcm16k } from '../src/audio.js';
import { openingSimilarity } from '../src/phonetic.js';
import { makeClips } from './eval-clips.js';

const COMMANDS = {
  en: ['Open Chrome', 'Open Notepad', 'Close tab', 'Scroll down', 'What time is it', 'Search for recipes', 'Take a screenshot', 'Show numbers', 'Snap left', 'Volume up', 'Open a new tab', 'Set a timer for 5 minutes'],
  sl: ['Odpri Chrome', 'Odpri beležnico', 'Zapri zavihek', 'Pomakni dol', 'Koliko je ura', 'Poišči recepte', 'Naredi posnetek zaslona', 'Pokaži številke', 'Povečaj glasnost', 'Odpri nov zavihek', 'Naslednja pesem', 'Zapri okno'],
};
const WAKE = {
  en: ['Hey Pilot', 'Hey Pilot, open Chrome', { text: 'Hey Pilot (Slovenian accent)', say: 'Hej pajlot', as: 'sl' }, { text: 'Hey Pilot, open Chrome (Slovenian accent)', say: 'Hej pajlot, oupen krom', as: 'sl' }],
  sl: ['Zbudi se', 'Zbudi se, odpri Krom'],
};
const TALK = {
  en: ['I will be back in ten minutes', 'The weather was lovely last week', 'Hey, how are you doing today', 'We need to talk about the budget', 'Can you pass me the salt please', 'The pilot episode was great', 'Wait, what did you say', 'They woke up late this morning',
    'Make a cup of tea and sit down', 'Hey, pass me the pillow', 'I told the pilot about it', 'What a beautiful day outside', 'He would like a quiet room', 'Let me check my calendar', 'High five, well done', 'The bus was late again', 'Look at that bird', 'I think we should wait', 'Happy birthday to you', 'Where did you put the keys'],
  sl: ['Danes bomo kuhali juho', 'Zamujam na sestanek', 'Kaj pa ti misliš o tem', 'Jutri gremo v hribe', 'Otrok se je zbudil ob šestih', 'Bodi previden na cesti', 'Ali lahko zapreš okno', 'To se mi zdi dobra ideja',
    'Budilka je zvonila ob sedmih', 'Hej, kako si kaj', 'Zdaj pa res ne vem', 'Zgodi se vsakemu', 'Zdi se mi prav', 'Bodi tiho, prosim', 'Vse je v redu', 'Pridi sem za trenutek', 'Kje so moji ključi', 'Dober dan, kako ste', 'Pilot je pristal v megli', 'Nocoj gledamo film'],
};
const WAKE_PHRASES = ['hey pilot', 'zbudi se']; // what VoxPilot listens for by default
const OPENING = 41600;

const percent = (n, total) => `${n}/${total} (${((100 * n) / Math.max(1, total)).toFixed(1)}%)`;
async function timed(times, run) { const at = performance.now(); const result = await run(); times.push(Math.round(performance.now() - at)); return result; }
const median = (values) => values.sort((a, b) => a - b)[Math.floor(values.length / 2)];

// --clips folder [talk]: only write the spoken commands (or ordinary talk) as 16-bit PCM, for the end-to-end test in
// tests/VoxPilot.Tests.
if (process.argv[2] === '--clips') {
  const folder = process.argv[3];
  await fs.mkdir(folder, { recursive: true });
  const list = [];
  for (const c of await makeClips(process.argv[4] === 'talk' ? TALK : COMMANDS, { speeds: [1, 1.2], fans: [0.01] })) {
    const file = `${list.length}.pcm`;
    await fs.writeFile(path.join(folder, file), Buffer.from(Int16Array.from(c.pcm, (v) => Math.max(-32768, Math.min(32767, v * 32767))).buffer));
    list.push({ file, text: c.text, lang: c.lang, who: `${c.who} x${c.speed}` });
  }
  await fs.writeFile(path.join(folder, 'clips.json'), JSON.stringify(list, null, 1));
  console.log(`${list.length} clips in ${folder}`);
  process.exit(0);
}

const report = [];

{
  const detector = await WakeDetector.load();
  const times = [], false_ = [];
  const heard = {};
  for (const c of await makeClips(WAKE)) {
    const r = await timed(times, () => detector.check(c.pcm.subarray(0, OPENING), WAKE_PHRASES));
    (heard[c.text] ??= []).push(r.heard);
  }
  const talk = await makeClips(TALK, { speeds: [1.1], fans: [0.01] });
  for (const c of talk) {
    const r = await detector.check(c.pcm.subarray(0, OPENING), WAKE_PHRASES);
    if (r.heard) false_.push(`${c.text} (${r.phrase} ${r.score})`);
  }
  await detector.dispose();
  const yes = Object.values(heard).flat();
  report.push(`wake phrase heard: ${percent(yes.filter(Boolean).length, yes.length)}, woken by other talk: ${percent(false_.length, talk.length)}, median ${median(times)} ms`);
  for (const [text, list] of Object.entries(heard)) report.push(`  ${text}: ${percent(list.filter(Boolean).length, list.length)}`);
  for (const f of false_) console.log(`woken by: ${f}`);
}

for (const id of process.argv.slice(2)) {
  const model = id === 'parakeet-v3' ? await Parakeet.load(2) : await Whisper.load(id, 2);
  for (const lang of ['en', 'sl']) {
    const set = await makeClips({ [lang]: COMMANDS[lang] });
    const times = [];
    let right = 0;
    for (const c of set) {
      const startedAt = Date.now();
      const text = model instanceof Whisper
        ? (await model.transcribe(c.pcm, { autoLanguages: ['en', 'sl'] })).text
        : await model.transcribe(preprocessPcm16k(c.pcm).pcm, ['en', 'sl']);
      times.push(Date.now() - startedAt);
      // Same tolerance as the app, which matches commands by sound.
      if (openingSimilarity(text, c.text) >= 0.86) right++;
      else console.log(`${id} ${lang} "${c.text}" -> "${text}"`);
    }
    report.push(`${id} ${lang} commands: ${percent(right, set.length)}, median ${median(times)} ms`);
  }
  await model.dispose();
}

console.log(`\nRESULTS (2 threads, ${process.platform} ${process.arch})`);
for (const line of report) console.log(line);
if (process.env.GITHUB_STEP_SUMMARY) await fs.appendFile(process.env.GITHUB_STEP_SUMMARY, `### Voice evaluation\n\n${report.map((l) => `- ${l}`).join('\n')}\n`);
