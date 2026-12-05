import { exec } from 'node:child_process';

/**
 * Multilingual Voice Command & System Control Engine for Windows.
 * Supports:
 *  - Custom user macros (any language trigger phrase -> app, shortcut, URL, text, shell)
 *  - System-wide dictation mode & inline "type / write / dictate ..." commands
 *  - Window control (focus, snap left/right/top/bottom, minimize, maximize, restore, close, desktop, alt-tab)
 *  - Mouse control (click, double-click, right-click, scroll, directional moves, 1-9 screen grid zones)
 *  - Keyboard shortcuts & navigation (copy, paste, undo, save, tabs, zoom, enter, escape, backspace, arrows)
 *  - App launching & web search
 *  - Hardware audio/media & screenshots
 *  - Multilingual synonyms across English, Spanish, German, French, Italian, Portuguese, Polish, Slavic & Russian
 */
export class IntentEngine {
  constructor(bridge) {
    this.bridge = bridge;
  }

  normalize(raw) {
    return (raw || '')
      .toLowerCase()
      .replace(/[.,!?;:"'«»„“”¿¡]/g, ' ')
      .replace(/\s+/g, ' ')
      .trim();
  }

  async executeTranscript(rawText, config = {}) {
    const original = (rawText || '').trim();
    const norm = this.normalize(original);
    if (!norm) {
      return { matched: false, actionType: 'none', summary: 'No speech detected' };
    }

    const mode = config.operatingMode || 'command'; // 'command' | 'dictation' | 'preview'
    const customCommands = Array.isArray(config.customCommands) ? config.customCommands : [];

    // 1. Always allow switching modes by voice
    if (/^(dictation mode|start dictation|modo dictado|diktiermodus|mode dictée|način narekovanja|режим диктовки)$/.test(norm)) {
      return {
        matched: true,
        actionType: 'mode_change',
        newMode: 'dictation',
        summary: 'Switched to continuous dictation mode',
        replyKey: 'dictation_on'
      };
    }

    if (/^(command mode|stop dictation|modo comando|befehlsmodus|mode commande|ukazni način|командный режим)$/.test(norm)) {
      return {
        matched: true,
        actionType: 'mode_change',
        newMode: 'command',
        summary: 'Switched to system command mode',
        replyKey: 'command_mode_on'
      };
    }

    // 2. Check custom user macros first (supports any language trigger!)
    for (const macro of customCommands) {
      if (macro.enabled === false) continue;
      const triggerNorm = this.normalize(macro.phrase);
      if (!triggerNorm) continue;
      if (norm === triggerNorm || norm.startsWith(triggerNorm + ' ')) {
        if (mode === 'preview') {
          return {
            matched: true,
            previewOnly: true,
            actionType: 'custom_macro',
            summary: `[Preview] Would run custom command "${macro.phrase}"`,
            spokenReply: macro.reply || `Previewing ${macro.phrase}`
          };
        }
        const detail = await this._runCustomMacro(macro);
        return {
          matched: true,
          actionType: 'custom_macro',
          summary: detail,
          spokenReply: macro.reply || detail
        };
      }
    }

    // 3. If in Pure Dictation Mode, type everything directly into active Windows app
    //    (while honoring punctuation/enter commands)
    if (mode === 'dictation') {
      if (/^(new line|press enter|enter|nueva línea|neue zeile|nouvelle ligne|nova vrstica)$/.test(norm)) {
        await this.bridge.send('shortcut', { name: 'enter' });
        return { matched: true, actionType: 'shortcut', summary: 'Inserted new line', replyKey: 'silent' };
      }
      if (/^(backspace|delete last|borrar|löschen)$/.test(norm)) {
        await this.bridge.send('shortcut', { name: 'backspace' });
        return { matched: true, actionType: 'shortcut', summary: 'Pressed Backspace', replyKey: 'silent' };
      }
      await this.bridge.send('type_text', { text: original + ' ', pressEnter: false });
      return {
        matched: true,
        actionType: 'dictation',
        summary: `Typed into active window: "${original}"`,
        replyKey: 'typed'
      };
    }

    // 4. Parse built-in multilingual OS commands
    const plan = this.parseCommand(original, norm);
    if (!plan) {
      // Optional auto-dictate fallback if enabled in settings
      if (config.unmatchedAsDictation) {
        if (mode !== 'preview') {
          await this.bridge.send('type_text', { text: original + ' ', pressEnter: false });
        }
        return {
          matched: true,
          actionType: 'dictation',
          summary: `Typed text: "${original}"`,
          replyKey: 'typed'
        };
      }
      return {
        matched: false,
        actionType: 'unrecognized',
        summary: `Heard "${original}" (no matching OS command)`,
        replyKey: 'unrecognized'
      };
    }

    if (mode === 'preview') {
      return {
        matched: true,
        previewOnly: true,
        actionType: plan.category,
        summary: `[Preview] ${plan.description}`,
        spokenReply: `Preview: ${plan.description}`
      };
    }

    const res = await this.bridge.send(plan.bridgeCmd, plan.params);
    return {
      matched: true,
      actionType: plan.category,
      summary: res.detail || plan.description,
      spokenReply: plan.spoken || res.detail || plan.description,
      data: res
    };
  }

  async _runCustomMacro(macro) {
    const kind = macro.actionType || 'launch_app';
    const val = (macro.target || '').trim();
    if (kind === 'launch_app') {
      const r = await this.bridge.send('launch_app', { target: val });
      return r.detail || `Launched ${val}`;
    }
    if (kind === 'open_url') {
      const r = await this.bridge.send('open_url', { url: val });
      return r.detail || `Opened ${val}`;
    }
    if (kind === 'shortcut') {
      const r = await this.bridge.send('shortcut', { name: val });
      return r.detail || `Triggered ${val}`;
    }
    if (kind === 'type_text') {
      await this.bridge.send('type_text', { text: val, pressEnter: Boolean(macro.pressEnter) });
      return `Typed custom snippet`;
    }
    if (kind === 'shell') {
      await new Promise((resolve, reject) => {
        exec(val, { windowsHide: true, timeout: 10000 }, (err) => (err ? reject(err) : resolve()));
      });
      return `Executed command: ${macro.phrase}`;
    }
    return `Executed ${macro.phrase}`;
  }

  parseCommand(original, norm) {
    // --- A. INLINE MULTILINGUAL DICTATION ("type ...", "write ...", "escribir ...", "schreibe ...", "napiši ...") ---
    const typePrefixMatch = original.match(
      /^(?:type|write|dictate|input|escribe|escribir|schreibe|schreib|écris|écrire|scrivi|napiši|upisi|upiši|напиши|введи)\s+(.+)$/i
    );
    if (typePrefixMatch) {
      let body = typePrefixMatch[1].trim();
      let pressEnter = false;
      if (/\b(?:and press enter|then enter|press enter)$/i.test(body)) {
        body = body.replace(/\s*(?:and press enter|then enter|press enter)$/i, '');
        pressEnter = true;
      }
      return {
        category: 'dictation',
        bridgeCmd: 'type_text',
        params: { text: body, pressEnter },
        description: `Typed "${body}"`,
        spoken: `Typed ${body}`
      };
    }

    // --- B. WEB SEARCH & URLS ---
    const searchMatch = original.match(
      /^(?:search(?:\s+the)?(?:\s+web|\s+google)?\s+for|google|buscar|suche nach|chercher|poišči|pretraži|найди)\s+(.+)$/i
    );
    if (searchMatch) {
      const query = searchMatch[1].trim();
      return {
        category: 'web',
        bridgeCmd: 'open_url',
        params: { url: `https://www.google.com/search?q=${encodeURIComponent(query)}` },
        description: `Searching web for "${query}"`,
        spoken: `Searching for ${query}`
      };
    }

    const websiteMatch = norm.match(/^(?:go to|open website|open site|abrir sitio|öffne seite)\s+([a-z0-9.-]+\.[a-z]{2,})$/i);
    if (websiteMatch) {
      return {
        category: 'web',
        bridgeCmd: 'open_url',
        params: { url: `https://${websiteMatch[1]}` },
        description: `Opening ${websiteMatch[1]}`,
        spoken: `Opening ${websiteMatch[1]}`
      };
    }

    // --- C. SCREENSHOT ---
    if (/\b(take screenshot|take a screenshot|capture screen|screenshot|captura de pantalla|bildschirmfoto|capture d écran|posnetek zaslona|скриншот)\b/.test(norm)) {
      return {
        category: 'system',
        bridgeCmd: 'screenshot',
        params: {},
        description: 'Captured full-screen screenshot',
        spoken: 'Screenshot saved'
      };
    }

    // --- D. MOUSE SCREEN GRID ZONES (1 - 9) ---
    const zoneMap = {
      one: 1, two: 2, three: 3, four: 4, five: 5, six: 6, seven: 7, eight: 8, nine: 9,
      'top left': 1, 'top center': 2, 'top right': 3,
      'middle left': 4, center: 5, 'middle right': 6,
      'bottom left': 7, 'bottom center': 8, 'bottom right': 9
    };
    const gridClickMatch = norm.match(/^(?:click|tap|klik|clic)\s+(?:zone|grid|box|area|polje|zona)\s+([1-9]|one|two|three|four|five|six|seven|eight|nine)$/);
    if (gridClickMatch) {
      const z = Number(gridClickMatch[1]) || zoneMap[gridClickMatch[1]] || 5;
      return {
        category: 'mouse',
        bridgeCmd: 'mouse',
        params: { action: 'click_zone', zone: z },
        description: `Clicked screen grid zone ${z}`,
        spoken: `Clicked zone ${z}`
      };
    }

    const gridMoveMatch = norm.match(/^(?:move to|zone|grid|go to zone|polje|zona)\s+([1-9]|one|two|three|four|five|six|seven|eight|nine)$/);
    if (gridMoveMatch) {
      const z = Number(gridMoveMatch[1]) || zoneMap[gridMoveMatch[1]] || 5;
      return {
        category: 'mouse',
        bridgeCmd: 'mouse',
        params: { action: 'move_zone', zone: z },
        description: `Moved cursor to screen zone ${z}`,
        spoken: `Zone ${z}`
      };
    }

    // --- E. MOUSE CLICKS, MOVES & SCROLLING ---
    if (/^(double click|double-click|doble clic|doppelklick|double clic|dvojni klik|двойной клик)$/.test(norm)) {
      return {
        category: 'mouse',
        bridgeCmd: 'mouse',
        params: { action: 'click', button: 'left', double: true },
        description: 'Double-clicked mouse',
        spoken: 'Double clicked'
      };
    }
    if (/^(right click|right-click|clic derecho|rechtsklick|clic droit|desni klik|правый клик)$/.test(norm)) {
      return {
        category: 'mouse',
        bridgeCmd: 'mouse',
        params: { action: 'click', button: 'right', double: false },
        description: 'Right-clicked mouse',
        spoken: 'Right clicked'
      };
    }
    if (/^(middle click|middle-click)$/.test(norm)) {
      return {
        category: 'mouse',
        bridgeCmd: 'mouse',
        params: { action: 'click', button: 'middle', double: false },
        description: 'Middle-clicked mouse',
        spoken: 'Middle clicked'
      };
    }
    if (/^(click|left click|click here|clic|klick|klik|клик|нажми)$/.test(norm)) {
      return {
        category: 'mouse',
        bridgeCmd: 'mouse',
        params: { action: 'click', button: 'left', double: false },
        description: 'Clicked left mouse button',
        spoken: 'Clicked'
      };
    }
    if (/^(center mouse|mouse center|center cursor)$/.test(norm)) {
      return {
        category: 'mouse',
        bridgeCmd: 'mouse',
        params: { action: 'center' },
        description: 'Centered mouse cursor',
        spoken: 'Cursor centered'
      };
    }

    const mouseMoveMatch = norm.match(/^(?:move\s+)?(?:mouse|cursor|kursor|maus|ratón)\s+(up|down|left|right|arriba|abajo|izquierda|derecha|hoch|runter|links|rechts|gor|dol|levo|desno)(?:\s+(\d+))?$/);
    if (mouseMoveMatch) {
      const dir = mouseMoveMatch[1];
      const step = mouseMoveMatch[2] ? Math.min(1200, Math.max(10, Number(mouseMoveMatch[2]))) : 140;
      let dx = 0;
      let dy = 0;
      if (['up', 'arriba', 'hoch', 'gor'].includes(dir)) dy = -step;
      if (['down', 'abajo', 'runter', 'dol'].includes(dir)) dy = step;
      if (['left', 'izquierda', 'links', 'levo'].includes(dir)) dx = -step;
      if (['right', 'derecha', 'rechts', 'desno'].includes(dir)) dx = step;
      return {
        category: 'mouse',
        bridgeCmd: 'mouse',
        params: { action: 'move_rel', dx, dy },
        description: `Moved mouse ${dir} (${step}px)`,
        spoken: `Mouse ${dir}`
      };
    }

    if (/^(scroll down|page down|desplazar abajo|nach unten scrollen|pomakni dol|прокрути вниз)$/.test(norm)) {
      return {
        category: 'mouse',
        bridgeCmd: 'mouse',
        params: { action: 'scroll', delta: -420 },
        description: 'Scrolled down',
        spoken: 'Scrolled down'
      };
    }
    if (/^(scroll up|desplazar arriba|nach oben scrollen|pomakni gor|прокрути вверх)$/.test(norm)) {
      return {
        category: 'mouse',
        bridgeCmd: 'mouse',
        params: { action: 'scroll', delta: 420 },
        description: 'Scrolled up',
        spoken: 'Scrolled up'
      };
    }

    // --- F. WINDOW MANAGEMENT ---
    if (/^(show desktop|desktop|minimize all|mostrar escritorio|desktop anzeigen|pokaži namizje|свернуть все)$/.test(norm)) {
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'show_desktop' },
        description: 'Toggled Windows desktop',
        spoken: 'Showing desktop'
      };
    }
    if (/^(switch window|next window|alt tab|cambiar ventana|fenster wechseln|preklopi okno|переключи окно)$/.test(norm)) {
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'alt_tab' },
        description: 'Switched active window',
        spoken: 'Switched window'
      };
    }
    if (/^(snap left|window left|dock left|ventana izquierda|fenster links|pripni levo)$/.test(norm)) {
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'snap_left' },
        description: 'Snapped window to left half',
        spoken: 'Snapped left'
      };
    }
    if (/^(snap right|window right|dock right|ventana derecha|fenster rechts|pripni desno)$/.test(norm)) {
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'snap_right' },
        description: 'Snapped window to right half',
        spoken: 'Snapped right'
      };
    }
    if (/^(snap top|window top)$/.test(norm)) {
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'snap_top' },
        description: 'Snapped window to top half',
        spoken: 'Snapped top'
      };
    }
    if (/^(snap bottom|window bottom)$/.test(norm)) {
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'snap_bottom' },
        description: 'Snapped window to bottom half',
        spoken: 'Snapped bottom'
      };
    }
    if (/^(maximize|maximize window|full screen|maximizar|maximieren|povečaj okno|разверни окно)$/.test(norm)) {
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'maximize' },
        description: 'Maximized active window',
        spoken: 'Window maximized'
      };
    }
    if (/^(minimize|minimize window|minimizar|minimieren|pomanjšaj okno|сверни окно)$/.test(norm)) {
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'minimize' },
        description: 'Minimized active window',
        spoken: 'Window minimized'
      };
    }
    if (/^(restore window|unmaximize|restaurar ventana|fenster wiederherstellen)$/.test(norm)) {
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'restore' },
        description: 'Restored window size',
        spoken: 'Window restored'
      };
    }
    if (/^(close window|close this window|cerrar ventana|fenster schließen|fermer la fenêtre|zapri okno|zatvori prozor|закрой окно)$/.test(norm)) {
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'close' },
        description: 'Closed active window',
        spoken: 'Window closed'
      };
    }
    if (/^(pin on top|always on top|keep on top)$/.test(norm)) {
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'always_on_top' },
        description: 'Pinned active window always on top',
        spoken: 'Pinned on top'
      };
    }

    const focusMatch = norm.match(/^(?:focus|switch to|bring up|fokussiere|preklopi na)\s+(.+)$/);
    if (focusMatch && !['dictation mode', 'command mode'].includes(focusMatch[1])) {
      const target = focusMatch[1].trim();
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'focus', target },
        description: `Focused window matching "${target}"`,
        spoken: `Focused ${target}`
      };
    }

    const closeNamedMatch = norm.match(/^(?:close|quit|exit|cerrar|schließe|zapri|zatvori|закрой)\s+(.+)$/);
    if (closeNamedMatch && !['tab', 'this tab', 'pestaña', 'zavihek'].includes(closeNamedMatch[1])) {
      const target = closeNamedMatch[1].trim();
      return {
        category: 'window',
        bridgeCmd: 'window_action',
        params: { action: 'close', target },
        description: `Closed window matching "${target}"`,
        spoken: `Closing ${target}`
      };
    }

    // --- G. VOLUME, MEDIA & SYSTEM SHORTCUTS ---
    const shortcutRules = [
      { re: /^(volume up|louder|turn it up|subir volumen|lauter|monte le son|glasneje|громче)$/, name: 'volume_up', desc: 'Increased system volume', say: 'Volume up' },
      { re: /^(volume down|quieter|softer|bajar volumen|leiser|baisse le son|tišje|тише)$/, name: 'volume_down', desc: 'Decreased system volume', say: 'Volume down' },
      { re: /^(mute|unmute|toggle mute|silenciar|stumm|muet|utišaj|без звука)$/, name: 'volume_mute', desc: 'Toggled system mute', say: 'Toggled mute' },
      { re: /^(play|pause|play pause|resume music|pause music|reproducir|pausar|wiedergabe|predvajaj|пауза)$/, name: 'media_play_pause', desc: 'Toggled media play/pause', say: 'Media toggled' },
      { re: /^(next track|next song|skip song|siguiente canción|nächster titel|naslednja pesem|следующий трек)$/, name: 'media_next', desc: 'Skipped to next media track', say: 'Next track' },
      { re: /^(previous track|previous song|canción anterior|vorheriger titel|prejšnja pesem|предыдущий трек)$/, name: 'media_prev', desc: 'Returned to previous track', say: 'Previous track' },
      { re: /^(copy|copy that|copiar|kopieren|copier|kopiraj|копировать)$/, name: 'copy', desc: 'Copied selection (Ctrl+C)', say: 'Copied' },
      { re: /^(paste|paste here|pegar|einfügen|coller|prilepi|вставить)$/, name: 'paste', desc: 'Pasted clipboard (Ctrl+V)', say: 'Pasted' },
      { re: /^(cut|cortar|ausschneiden|couper|izreži|вырезать)$/, name: 'cut', desc: 'Cut selection (Ctrl+X)', say: 'Cut' },
      { re: /^(undo|undo that|deshacer|rückgängig|annuler|razveljavi|отменить)$/, name: 'undo', desc: 'Undid last action (Ctrl+Z)', say: 'Undone' },
      { re: /^(redo|rehacer|wiederholen|rétablir|uveljavi|повторить)$/, name: 'redo', desc: 'Redid action (Ctrl+Y)', say: 'Redone' },
      { re: /^(save|save file|guardar|speichern|enregistrer|shrani|сохранить)$/, name: 'save', desc: 'Saved active file (Ctrl+S)', say: 'Saved' },
      { re: /^(select all|seleccionar todo|alles auswählen|tout sélectionner|izberi vse|выделить все)$/, name: 'select_all', desc: 'Selected all (Ctrl+A)', say: 'Selected all' },
      { re: /^(find|find in page|buscar en página|suchen)$/, name: 'find', desc: 'Opened Find bar (Ctrl+F)', say: 'Opened find' },
      { re: /^(new tab|open tab|nueva pestaña|neuer tab|nouvel onglet|nov zavihek|новая вкладка)$/, name: 'new_tab', desc: 'Opened new tab (Ctrl+T)', say: 'New tab' },
      { re: /^(close tab|close this tab|cerrar pestaña|tab schließen|fermer l onglet|zapri zavihek|закрой вкладку)$/, name: 'close_tab', desc: 'Closed tab (Ctrl+W)', say: 'Closed tab' },
      { re: /^(reopen tab|restore tab)$/, name: 'reopen_tab', desc: 'Reopened closed tab', say: 'Reopened tab' },
      { re: /^(next tab|switch tab)$/, name: 'next_tab', desc: 'Switched to next tab', say: 'Next tab' },
      { re: /^(previous tab)$/, name: 'prev_tab', desc: 'Switched to previous tab', say: 'Previous tab' },
      { re: /^(refresh|reload|reload page|actualizar|neu laden|osveži|обновить)$/, name: 'refresh', desc: 'Refreshed active view (F5)', say: 'Refreshed' },
      { re: /^(zoom in|acercar|vergrößern|povečaj)$/, name: 'zoom_in', desc: 'Zoomed in', say: 'Zoomed in' },
      { re: /^(zoom out|alejar|verkleinern|pomanjšaj)$/, name: 'zoom_out', desc: 'Zoomed out', say: 'Zoomed out' },
      { re: /^(reset zoom)$/, name: 'zoom_reset', desc: 'Reset zoom to 100%', say: 'Zoom reset' },
      { re: /^(press enter|enter|submit|new line|intro|eingabe|potrdi)$/, name: 'enter', desc: 'Pressed Enter', say: 'Enter' },
      { re: /^(press escape|escape|cancel|abbrechen|prekliči)$/, name: 'escape', desc: 'Pressed Escape', say: 'Escape' },
      { re: /^(press tab|next field)$/, name: 'tab', desc: 'Pressed Tab', say: 'Tab' },
      { re: /^(press space|spacebar)$/, name: 'space', desc: 'Pressed Space', say: 'Space' },
      { re: /^(backspace|delete character|borrar)$/, name: 'backspace', desc: 'Pressed Backspace', say: 'Backspace' },
      { re: /^(press delete|delete selection|izbriši)$/, name: 'delete', desc: 'Pressed Delete', say: 'Deleted' },
      { re: /^(virtual desktop left|desktop left)$/, name: 'desktop_left', desc: 'Switched to left virtual desktop', say: 'Left desktop' },
      { re: /^(virtual desktop right|desktop right)$/, name: 'desktop_right', desc: 'Switched to right virtual desktop', say: 'Right desktop' },
      { re: /^(task view|mission control)$/, name: 'task_view', desc: 'Opened Windows Task View', say: 'Task view' },
      { re: /^(start menu|open start)$/, name: 'start_menu', desc: 'Opened Windows Start Menu', say: 'Start menu' },
      { re: /^(lock computer|lock pc|lock screen|bloquear equipo|computer sperren|zakleni računalnik)$/, name: 'lock_pc', desc: 'Locked Windows workstation', say: 'Workstation locked' }
    ];

    for (const rule of shortcutRules) {
      if (rule.re.test(norm)) {
        return {
          category: 'shortcut',
          bridgeCmd: 'shortcut',
          params: { name: rule.name },
          description: rule.desc,
          spoken: rule.say
        };
      }
    }

    // --- H. LAUNCH WINDOWS APPS & FOLDERS (Multilingual verbs!) ---
    const launchMatch = norm.match(
      /^(?:open|launch|start|run|abrir|abre|iniciar|öffne|öffnen|starte|ouvrir|lance|apri|odpri|zaženi|otvori|pokreni|открой|запусти)\s+(.+)$/
    );
    if (launchMatch) {
      let appTarget = launchMatch[1]
        .replace(/\b(app|application|program|programa|anwendung|aplikacijo|aplikaciju|программу)\b/g, '')
        .trim();

      // Translate common multilingual app names to Windows targets
      const appAliases = {
        'bloc de notas': 'notepad',
        editor: 'notepad',
        beležnica: 'notepad',
        beležnico: 'notepad',
        beleznica: 'notepad',
        beleznico: 'notepad',
        bilježnica: 'notepad',
        bilježnicu: 'notepad',
        блокнот: 'notepad',
        calculadora: 'calculator',
        rechner: 'calculator',
        taschenrechner: 'calculator',
        calculatrice: 'calculator',
        kalkulator: 'calculator',
        калькулятор: 'calculator',
        configuración: 'settings',
        ajustes: 'settings',
        einstellungen: 'settings',
        paramètres: 'settings',
        nastavitve: 'settings',
        postavke: 'settings',
        настройки: 'settings',
        explorador: 'explorer',
        'datei explorer': 'explorer',
        raziskovalec: 'explorer',
        проводник: 'explorer',
        'administrador de tareas': 'task manager',
        'task-manager': 'task manager',
        'upravitelj opravil': 'task manager',
        'диспетчер задач': 'task manager',
        navegador: 'browser',
        brskalnik: 'browser',
        браузер: 'browser'
      };

      if (appAliases[appTarget]) {
        appTarget = appAliases[appTarget];
      }

      if (appTarget) {
        return {
          category: 'app',
          bridgeCmd: 'launch_app',
          params: { target: appTarget },
          description: `Launched ${appTarget}`,
          spoken: `Opening ${appTarget}`
        };
      }
    }

    return null;
  }
}
