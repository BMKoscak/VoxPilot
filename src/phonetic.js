/**
 * Sound-alike comparison of short phrases, the same rules as desktop/Services/FuzzyPhrase.cs: ignores spaces,
 * diacritics and doubled letters, and treats letters that Whisper confuses as equal.
 */
export function soundKey(text) {
  let s = (text || '').toLowerCase().normalize('NFD').replace(/\p{M}/gu, '').replace(/[^\p{L}\p{N}]/gu, '');
  for (const [from, to] of [['sch', 's'], ['ph', 'f'], ['th', 't'], ['ck', 'k'], ['ch', 'k'], ['qu', 'kv'], ['dj', 'j'],
    ['ow', 'au'], ['ou', 'au'], ['ea', 'i'], ['ee', 'i'], ['oo', 'u'], ['c', 'k']]) s = s.replaceAll(from, to);
  const same = { w: 'v', y: 'i', q: 'k', x: 'k', g: 'k', b: 'p', d: 't', z: 's' };
  let key = '';
  for (const ch of s) {
    const c = same[ch] ?? ch;
    if (c !== key[key.length - 1]) key += c;
  }
  return key;
}

function distance(a, b) {
  let prev = Array.from({ length: b.length + 1 }, (_, i) => i);
  for (let i = 1; i <= a.length; i++) {
    const row = [i];
    for (let j = 1; j <= b.length; j++) row[j] = Math.min(prev[j] + 1, row[j - 1] + 1, prev[j - 1] + (a[i - 1] === b[j - 1] ? 0 : 1));
    prev = row;
  }
  return prev[b.length];
}

/** How well the phrase matches the beginning of the text (up to two words may come first), 0..1. */
export function openingSimilarity(text, phrase) {
  const words = (text || '').split(/\s+/).filter(Boolean);
  const wanted = soundKey(phrase);
  if (!wanted || words.length === 0) return 0;
  const length = phrase.trim().split(/\s+/).length;
  let best = 0;
  for (let start = 0; start <= Math.min(2, words.length - 1); start++) {
    for (let n = 1; n <= length + 2 && start + n <= words.length; n++) {
      const key = soundKey(words.slice(start, start + n).join(''));
      if (key) best = Math.max(best, 1 - distance(key, wanted) / Math.max(key.length, wanted.length));
    }
  }
  return best;
}
