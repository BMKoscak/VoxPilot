import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { pipeline, env } from '@huggingface/transformers';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const PROJECT_ROOT = path.resolve(__dirname, '..');
const MODELS_DIR = path.join(PROJECT_ROOT, 'models');

env.cacheDir = MODELS_DIR;

/**
 * Rich exemplar bank for zero-shot neural semantic command classification via all-MiniLM-L6-v2.
 * Allows users to phrase commands naturally ("turn the sound up a bit", "put this window on the left",
 * "get rid of this window", "can you make a new folder") instead of memorizing rigid phrases.
 */
const INTENT_EXEMPLARS = {
  standby: [
    'go to sleep', 'enter standby mode', 'stop listening to me', 'pause voice control',
    'take a break and sleep', 'switch to standby', 'pojdi spat', 'pojdi v pripravljenost', 'nehaj poslušati'
  ],
  wake_up: [
    'wake up', 'start listening again', 'hey pilot wake up', 'resume voice control',
    'zbudi se', 'začni poslušati'
  ],
  show_numbers: [
    'show numbers on screen', 'display clickable numbers', 'number all buttons',
    'put numbers on buttons so i can click', 'pokaži številke na zaslonu', 'številke'
  ],
  show_grid: [
    'show the mouse grid', 'open screen grid', 'display 9 zone grid',
    'pokaži mrežo na zaslonu', 'mreža miške'
  ],
  hide_overlay: [
    'hide the numbers', 'close the grid', 'remove overlay from screen', 'cancel numbers', 'skrij številke', 'skrij mrežo'
  ],
  window_close: [
    'close this window', 'close the current app', 'quit this program', 'exit this window',
    'shut this window down', 'get rid of this window', 'zapri to okno', 'zapri tole', 'zapri program'
  ],
  window_maximize: [
    'maximize this window', 'make this window full screen', 'expand window to fill screen',
    'make it bigger full screen', 'povečaj okno čez cel zaslon', 'povečaj tole'
  ],
  window_minimize: [
    'minimize this window', 'hide this window', 'put window down to taskbar',
    'pomanjšaj okno', 'skrij to okno'
  ],
  window_snap_left: [
    'snap this window to the left', 'put window on the left side of screen', 'move window to left half',
    'dock window left', 'pripni okno na levo stran', 'daj okno levo'
  ],
  window_snap_right: [
    'snap this window to the right', 'put window on the right side of screen', 'move window to right half',
    'dock window right', 'pripni okno na desno stran', 'daj okno desno'
  ],
  show_desktop: [
    'show my desktop', 'minimize everything', 'go to the desktop', 'clear all windows',
    'pokaži namizje', 'pomanjšaj vsa okna'
  ],
  switch_window: [
    'switch to another window', 'go to previous window', 'alt tab to next app', 'change active window',
    'preklopi na drugo okno', 'zamenjaj okno'
  ],
  volume_up: [
    'turn the volume up', 'make the sound louder', 'increase audio volume', 'turn it up a bit',
    'raise the volume', 'daj bolj naglas', 'povečaj glasnost', 'glasneje'
  ],
  volume_down: [
    'turn the volume down', 'make it quieter', 'lower the sound', 'decrease audio volume',
    'turn it down a bit', 'daj bolj potiho', 'zmanjšaj glasnost', 'tišje'
  ],
  volume_mute: [
    'mute the audio', 'silence the speakers', 'turn sound off', 'unmute the computer',
    'utišaj zvok', 'izklopi zvok'
  ],
  media_play_pause: [
    'pause the music', 'play the video', 'resume playing', 'stop the music', 'predvajaj glasbo', 'ustavi glasbo'
  ],
  media_next: [
    'skip to next song', 'play the next track', 'next video', 'naslednja pesem'
  ],
  screenshot: [
    'take a screenshot', 'capture the screen', 'save a picture of my screen', 'screen capture',
    'naredi posnetek zaslona', 'slikaj zaslon'
  ],
  scroll_down: [
    'scroll down the page', 'move down on this page', 'go further down', 'page down',
    'pomakni se navzdol', 'pojdi dol po strani', 'skrolaj dol'
  ],
  scroll_up: [
    'scroll up the page', 'go back up to the top', 'move page up', 'page up',
    'pomakni se navzgor', 'pojdi gor po strani', 'skrolaj gor'
  ],
  click_here: [
    'click right here', 'click this', 'click that', 'left click where my mouse is',
    'klikni tukaj', 'klikni tole', 'klikni na to'
  ],
  double_click_here: [
    'double click here', 'open this item under the cursor', 'open this', 'open that', 'double click that',
    'dvoklikni tukaj', 'odpri tole pod miško'
  ],
  right_click_here: [
    'right click here', 'open context menu here', 'right click on this', 'desni klik tukaj'
  ],
  scratch_that: [
    'delete what i just dictated', 'scratch that', 'erase the last sentence', 'undo my last dictation',
    'izbriši kar sem rekel', 'zradiraj zadnje'
  ],
  new_google_doc: [
    'create a new google doc', 'make a blank google document', 'start a new document in google docs',
    'ustvari nov google dokument'
  ],
  open_google_docs: [
    'open google docs', 'go to google documents', 'launch google docs', 'odpri google dokumente'
  ],
  new_google_sheet: [
    'create a new google spreadsheet', 'make a new google sheet', 'ustvari novo preglednico'
  ],
  compose_email: [
    'write a new email', 'compose an email message', 'draft an email', 'send an email',
    'napiši elektronsko pošto', 'napiši nov mail', 'pošlji e pošto'
  ],
  create_folder: [
    'make a new folder', 'create a new folder here', 'make a new map', 'create a directory',
    'ustvari novo mapo', 'naredi novo mapo'
  ],
  create_file: [
    'create a new file', 'make a new text document', 'create a new note file',
    'ustvari novo datoteko', 'naredi nov dokument'
  ],
  launch_app: [
    'open application', 'launch program', 'start the app', 'can you open', 'please open',
    'odpri aplikacijo', 'zaženi program', 'prosim odpri'
  ],
  web_search: [
    'search the web for', 'look up on google', 'search google for', 'poišči na spletu', 'poguglaj'
  ],
  copy: ['copy selection', 'copy this text', 'kopiraj to'],
  paste: ['paste from clipboard', 'paste it here', 'prilepi tukaj'],
  save: ['save this file', 'save changes', 'shrani datoteko', 'shrani'],
  undo: ['undo last change', 'step back undo', 'razveljavi'],
  select_all: ['select everything', 'highlight all text', 'izberi vse'],
  new_tab: ['open a new browser tab', 'make a new tab', 'odpri nov zavihek'],
  close_tab: ['close this browser tab', 'shut current tab', 'zapri ta zavihek']
};

export class SemanticCommandRouter {
  constructor() {
    this.embedder = null;
    this.loading = null;
    this.indexedExemplars = []; // { intent, vector: Float32Array }
  }

  async ensureReady() {
    if (this.embedder && this.indexedExemplars.length > 0) return;
    if (this.loading) return this.loading;

    this.loading = (async () => {
      try {
        const loadPipe = (localOnly) => pipeline('feature-extraction', 'Xenova/all-MiniLM-L6-v2', {
          dtype: 'q8',
          cache_dir: MODELS_DIR,
          local_files_only: localOnly,
          session_options: { intraOpNumThreads: 2, interOpNumThreads: 1 }
        });

        try {
          this.embedder = await loadPipe(true);
        } catch {
          this.embedder = await loadPipe(false);
        }

        const allPhrases = [];
        const allIntents = [];
        for (const [intent, list] of Object.entries(INTENT_EXEMPLARS)) {
          for (const phrase of list) {
            allPhrases.push(phrase);
            allIntents.push(intent);
          }
        }

        const out = await this.embedder(allPhrases, { pooling: 'mean', normalize: true });
        const dim = out.dims[1];
        this.indexedExemplars = [];
        for (let i = 0; i < allPhrases.length; i++) {
          const slice = out.data.slice(i * dim, (i + 1) * dim);
          this.indexedExemplars.push({ intent: allIntents[i], vector: slice });
        }
      } finally {
        this.loading = null;
      }
    })();

    return this.loading;
  }

  /**
   * Strips conversational polite prefixes in English, Slovenian, German, Spanish, French
   * so both slot extraction and semantic similarity focus on the core instruction.
   */
  stripPoliteWrappers(text) {
    if (!text) return '';
    return text
      .replace(/^(?:hey\s+pilot|voxpilot|hej|ej|ok|okay|no|dobro)[,\s]+/i, '')
      .replace(/^(?:can you|could you|would you|will you|i want to|i'd like to|i would like to|please|go ahead and)\s+/i, '')
      .replace(/^(?:please|just)\s+/i, '')
      .replace(/^(?:prosim|lepo prosim|a lahko|ali lahko|mi lahko|a mi lahko|bi lahko|rad bi|rada bi|želim|daj prosim|daj)\s+/i, '')
      .replace(/^(?:bitte|kannst du|könntest du|ich möchte)\s+/i, '')
      .replace(/^(?:por favor|puedes|podrías|quiero)\s+/i, '')
      .replace(/\s+(?:for me|right now|please|prosim|za mene|zame|zdaj)$/i, '')
      .trim();
  }

  /**
   * Classifies any natural utterance (and optional Whisper English translation) into an OS intent
   * with cosine confidence score + extracted target argument.
   */
  async classify(nativeText, englishTranslatedText = '') {
    await this.ensureReady();
    if (!this.embedder || this.indexedExemplars.length === 0) {
      return { intent: 'none', confidence: 0, slot: '' };
    }

    const cleanNative = this.stripPoliteWrappers(nativeText);
    const cleanEng = englishTranslatedText ? this.stripPoliteWrappers(englishTranslatedText) : '';

    const candidates = [cleanNative];
    if (cleanEng && cleanEng.toLowerCase() !== cleanNative.toLowerCase()) {
      candidates.push(cleanEng);
    }

    const out = await this.embedder(candidates, { pooling: 'mean', normalize: true });
    const dim = out.dims[1];

    let bestIntent = 'none';
    let bestScore = -1;

    for (let c = 0; c < candidates.length; c++) {
      const qVec = out.data.slice(c * dim, (c + 1) * dim);
      for (const ex of this.indexedExemplars) {
        let dot = 0;
        for (let d = 0; d < dim; d++) dot += qVec[d] * ex.vector[d];
        if (dot > bestScore) {
          bestScore = dot;
          bestIntent = ex.intent;
        }
      }
    }

    const slot = this.extractSlot(bestIntent, cleanNative, cleanEng);
    return {
      intent: bestIntent,
      confidence: Number(bestScore.toFixed(3)),
      slot,
      cleanedNative: cleanNative,
      cleanedEnglish: cleanEng
    };
  }

  extractSlot(intent, cleanNative, cleanEng) {
    const primary = cleanEng || cleanNative;

    if (intent === 'launch_app') {
      // Extract app target from BOTH native & English, preferring native when it preserves user nicknames!
      const stripVerb = (s) => s
        .replace(/^(?:open|launch|start|run|fire up|odpri|odprej|odprite|zaženi|poženi|prižgi|otvori|pokreni|öffne|starte|abrir|abre|ouvrir)\s+(?:mi\s+|up\s+|the\s+)?/i, '')
        .replace(/\b(?:app|application|program|aplikacijo|aplikacija|program)\b/gi, '')
        .trim();

      const natSlot = stripVerb(cleanNative);
      const engSlot = cleanEng ? stripVerb(cleanEng) : '';
      if (natSlot && natSlot.length < cleanNative.length) return natSlot;
      if (engSlot && engSlot.length < (cleanEng || '').length) return engSlot;
      return natSlot || engSlot;
    }

    if (intent === 'create_folder') {
      const m = primary.match(/(?:folder|directory|map|mapo|mapa|ordner|carpeta|dossier)(?:\s+(?:called|named|z imenom|namens|llamada))?\s+(.+)$/i)
             || cleanNative.match(/(?:mapo|mapa|folder)(?:\s+(?:z imenom|imenovano))?\s+(.+)$/i);
      return m ? m[1].trim() : '';
    }

    if (intent === 'create_file') {
      const m = primary.match(/(?:file|document|note|datoteko|datoteka|dokument)(?:\s+(?:called|named|z imenom))?\s+(.+)$/i)
             || cleanNative.match(/(?:datoteko|datoteka|dokument)(?:\s+(?:z imenom))?\s+(.+)$/i);
      return m ? m[1].trim() : '';
    }

    if (intent === 'web_search' || intent === 'youtube_search') {
      const m = cleanNative.match(/(?:for|about|poišči|za|nach|sobre)\s+(.+)$/i)
             || primary.match(/(?:for|about|search)\s+(.+)$/i);
      return m ? m[1].trim() : '';
    }

    return '';
  }
}
