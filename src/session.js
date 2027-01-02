import os from 'node:os';

// The runtime keeps freed memory for the next sentence. That is a little faster, but holds on to about 350 MB, which an
// 8 GB laptop needs for other things.
const KEEP_MEMORY = os.totalmem() > 9 * 1024 ** 3;

export const sessionOptions = (threads) => ({
  intraOpNumThreads: threads, interOpNumThreads: 1, enableCpuMemArena: KEEP_MEMORY, enableMemPattern: !KEEP_MEMORY,
});

/**
 * Antivirus programs scan a large file the moment it was downloaded and keep others out until they are done. Loading a
 * model then fails with "system error number 13" although nothing is wrong, so wait and try again.
 */
export async function whenUnlocked(load, waits = [500, 1000, 2000, 4000, 8000]) {
  for (const wait of waits) {
    try { return await load(); }
    catch (error) { if (!isLocked(error)) throw error; }
    await new Promise((resolve) => setTimeout(resolve, wait));
  }
  return load();
}

const isLocked = (error) => /system error number (5|13|32|33)\b/.test(error?.message) || ['EACCES', 'EBUSY', 'EPERM'].includes(error?.code);
