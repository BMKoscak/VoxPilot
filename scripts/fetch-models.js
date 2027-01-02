// Downloads speech models into VOXPILOT_MODELS_DIR (used when building the installer and by the tests).
//   node scripts/fetch-models.js whisper-tiny whisper-base
import { Whisper } from '../src/whisper.js';
import { Parakeet } from '../src/parakeet.js';

for (const id of process.argv.slice(2)) {
  const report = (phase, percent) => { if (percent % 25 === 0) console.log(`${id}: ${phase} ${percent}%`); };
  const model = id === 'parakeet-v3' ? await Parakeet.load(2, report) : await Whisper.load(id, 2, report);
  await model.dispose();
  console.log(`${id}: ready`);
}
