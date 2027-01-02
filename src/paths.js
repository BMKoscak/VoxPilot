import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { env } from '@huggingface/transformers';

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');

/** Downloaded models. Kept outside the program folder, so updates do not delete them. */
export const MODELS_DIR = process.env.VOXPILOT_MODELS_DIR || path.join(ROOT, 'models');
/** Models shipped with the installer: VoxPilot works right after setup, without internet. */
export const BUNDLED_MODELS_DIR = process.env.VOXPILOT_BUNDLED_MODELS_DIR || path.join(ROOT, 'models');

env.cacheDir = MODELS_DIR;
env.localModelPath = BUNDLED_MODELS_DIR;
env.allowLocalModels = true;
env.allowRemoteModels = true;
