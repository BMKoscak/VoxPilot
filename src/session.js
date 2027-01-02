import os from 'node:os';

// The runtime keeps freed memory for the next sentence. That is a little faster, but holds on to about 350 MB, which an
// 8 GB laptop needs for other things.
const KEEP_MEMORY = os.totalmem() > 9 * 1024 ** 3;

export const sessionOptions = (threads) => ({
  intraOpNumThreads: threads, interOpNumThreads: 1, enableCpuMemArena: KEEP_MEMORY, enableMemPattern: !KEEP_MEMORY,
});
