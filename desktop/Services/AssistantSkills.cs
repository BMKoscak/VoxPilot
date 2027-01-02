using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VoxPilot.Core;
using VoxPilot.Models;

namespace VoxPilot.Services;

/// <summary>
/// Phone-assistant style built-in skills that run fully offline (weather is the only one that goes online,
/// to the free, keyless Open-Meteo service). Answers come back as spoken replies in Slovenian or English,
/// whichever language the question was asked in.
///
///  - time / date / day of week
///  - timers, alarms and reminders (persisted, they survive a restart) + list / cancel / "how much time is left"
///  - calculator ("koliko je 12 krat 7", "15 percent of 80", "square root of 81")
///  - unit conversion (length, mass, volume, temperature, speed, time)
///  - weather now / tomorrow for the home city or a named city
///  - battery level, coin flip, dice, random number, jokes, small talk, "what can you do"
/// </summary>
public sealed class AssistantSkills : IDisposable
{
    /// <summary>Raised (on a worker thread) when a timer/alarm/reminder fires or an async answer is ready.
    /// Args: text to speak + show, language code, urgent (alarm-style: chime + notification).</summary>
    public event Action<string, string, bool>? Announce;

    private readonly string _storePath;
    private readonly object _lock = new();
    private readonly List<ScheduledItem> _items = new();
    private readonly System.Threading.Timer _ticker;
    private static readonly HttpClient Http = CreateHttp();
    private static readonly Random Rng = new();

    private readonly Func<BatteryInfo> _battery;

    public AssistantSkills(string dataDir, Func<BatteryInfo> battery)
    {
        _battery = battery;
        _storePath = Path.Combine(dataDir, "assistant_schedule.json");
        _ticker = new System.Threading.Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
        Load();
        Reschedule();
    }

    public void Dispose() => _ticker.Dispose();

    /// <summary>
    /// Sleeps until the next timer, alarm or reminder is due instead of waking the processor every second.
    /// Called again after the laptop resumes, because timers stand still while it sleeps.
    /// </summary>
    public void Reschedule()
    {
        DateTimeOffset? next;
        lock (_lock) next = _items.Count == 0 ? null : _items.Min(i => i.Due);
        if (next == null) { _ticker.Change(Timeout.Infinite, Timeout.Infinite); return; }
        double ms = Math.Clamp((next.Value - DateTimeOffset.Now).TotalMilliseconds, 20, TimeSpan.FromHours(6).TotalMilliseconds);
        _ticker.Change((long)ms, Timeout.Infinite);
    }

    // =====================================================================================================
    // ENTRY POINT
    // =====================================================================================================

    /// <param name="raw">Transcript as heard (keeps digits, decimal points, colons).</param>
    /// <param name="norm">SpeechText.Normalize(raw).</param>
    /// <param name="textFieldFocused">When true, bare maths like "12 plus 7" is left for dictation.</param>
    public BrainDecision? TryHandle(string raw, string norm, AppConfig config, bool textFieldFocused)
    {
        if (string.IsNullOrWhiteSpace(norm)) return null;
        string q = StripLead(norm);
        if (q.Length == 0) return null;
        string lang = DetectLanguage(q, config.EffectiveUiLanguage);

        return TrySetHomeCity(q, lang, config)
            ?? TryTimeAndDate(q, lang)
            ?? TryCancel(q, lang)
            ?? TryListScheduled(q, lang)
            ?? TryTimeLeft(q, lang)
            ?? TryReminder(q, lang)
            ?? TryAlarm(q, lang)
            ?? TryTimer(q, lang)
            ?? TryWeather(q, lang, config)
            ?? TryConversion(raw, q, lang)
            ?? TryCalculator(raw, lang, requireTrigger: textFieldFocused)
            ?? TryFun(q, lang)
            ?? TryBattery(q, lang)
            ?? TrySmallTalk(q, lang);
    }

    private static string StripLead(string norm)
    {
        string s = norm;
        for (int i = 0; i < 3; i++)
        {
            string before = s;
            s = Regex.Replace(s, @"^(?:hey pilot|hej pilot|ok pilot|okej pilot|pilot|voxpilot|hey|hej|okay|ok|okej|please|prosim|a lahko|lahko|can you|could you|would you|ali|a|pa|in|zdaj|sedaj|so|well|no)\s+", "");
            s = Regex.Replace(s, @"\s+(?:please|prosim|thanks|hvala)$", "");
            if (s == before) break;
        }
        return s.Trim();
    }

    private static readonly Regex SlWords = new(
        @"\b(koliko|je|ura|uri|ure|uro|čez|cez|nastavi|opomni|opomnik\w*|vreme\w*|danes|jutri|kateri|katera|katero|datum|pretvori|krat|deljeno|časovnik\w*|casovnik\w*|budilk\w*|ob|zbudi|kaj|kdo|si|hvala|živjo|zivjo|zdravo|vrzi|kovanec|kocko|baterij\w*|odstot\w*|koren|mesto|moje|minut\w*|sekund\w*|pol|prekliči|preklici|ustavi|izbriši|izbrisi|znaš|znas|kako|dež\w*|dez\w*|bo|kakšno|kaksno|kakšna|kaksna|stopinj\w*|izračunaj|izracunaj|povej|šalo|salo|vic|dan|da|naj|me|mi|ti|zunaj|živim|zivim|ima|gre|smo|sneg\w*)\b",
        RegexOptions.Compiled);
    private static readonly Regex EnWords = new(
        @"\b(what|whats|is|the|set|timer|timers|remind|reminder\w*|how|weather|convert|for|in|to|it|a|an|me|my|time|date|day|today|tomorrow|alarm|alarms|minutes?|seconds?|hours?|cancel|stop|calculate|times|plus|minus|divided|percent|tell|joke|who|are|you|your|can|do|flip|coin|roll|dice|battery|will|rain|wake|up|left|of|and|at|i|thanks|hello|hi)\b",
        RegexOptions.Compiled);

    private static string DetectLanguage(string q, string uiLang)
    {
        int sl = SlWords.Matches(q).Count;
        int en = EnWords.Matches(q).Count;
        if (sl > en) return "sl";
        if (en > sl) return "en";
        return uiLang == "sl" ? "sl" : "en";
    }

    private static bool Sl(string lang) => lang == "sl";
    private static CultureInfo Culture(string lang) => CultureInfo.GetCultureInfo(Sl(lang) ? "sl-SI" : "en-US");

    private static BrainDecision Reply(string text, string lang, string? banner = null) => new()
    {
        Handled = true,
        ActionCategory = "Assistant",
        StatusFeedback = banner ?? text,
        TalkbackText = text,
        TalkbackLanguage = lang
    };

    // =====================================================================================================
    // TIME & DATE
    // =====================================================================================================

    private static BrainDecision? TryTimeAndDate(string q, string lang)
    {
        var now = DateTime.Now;
        if (Regex.IsMatch(q, @"^(?:what(?: s| is)? the time(?: now| right now)?|whats the time|what time is it(?: now| right now)?|tell me the time|time|the time|current time|koliko je ura(?: zdaj| sedaj)?|koliko je ura zdaj|koliko je sedaj ura|koliko je zdaj ura|kolko je ura|ura|koliko ura)$"))
        {
            return Sl(lang)
                ? Reply($"Ura je {now:H.mm}.", lang)
                : Reply($"It's {now.ToString("h:mm tt", CultureInfo.GetCultureInfo("en-US"))}.", lang);
        }

        if (Regex.IsMatch(q, @"^(?:what(?: s| is)? (?:the )?(?:date|day)(?: today| is it today| is it| is today)?|whats (?:the )?(?:date|day)(?: today)?|what day is (?:it|today)(?: today)?|what is today s date|today s date|todays date|date|kateri dan je (?:danes|to)|kateri je danes dan|kaj je danes|kateri datum je(?: danes)?|katerega smo danes|katerega je danes|kateri je danes|koliko je danes|datum|kaj je danes za dan|kateri dan je)$"))
        {
            var ci = Culture(lang);
            return Sl(lang)
                ? Reply($"Danes je {now.ToString("dddd, d. MMMM yyyy", ci)}.", lang)
                : Reply($"Today is {now.ToString("dddd, MMMM d, yyyy", ci)}.", lang);
        }

        if (Regex.IsMatch(q, @"^(?:what(?: s| is)? (?:the )?date tomorrow|what day is (?:it )?tomorrow|kateri dan je jutri|katerega (?:je|bo) jutri|kateri datum je jutri)$"))
        {
            var t = now.AddDays(1);
            var ci = Culture(lang);
            return Sl(lang)
                ? Reply($"Jutri bo {t.ToString("dddd, d. MMMM", ci)}.", lang)
                : Reply($"Tomorrow is {t.ToString("dddd, MMMM d", ci)}.", lang);
        }
        return null;
    }

    // =====================================================================================================
    // TIMERS / ALARMS / REMINDERS
    // =====================================================================================================

    public enum ItemKind { Timer, Alarm, Reminder }

    public sealed class ScheduledItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public ItemKind Kind { get; set; }
        public DateTimeOffset Due { get; set; }
        public string Label { get; set; } = "";
        public string Lang { get; set; } = "en";
        public double DurationSeconds { get; set; }
    }

    private const string DurationUnits =
        @"hours?|hrs?|ur[aeio]?|h|minutes?|minut[aeio]?|mins?|min|seconds?|secs?|sekund[aeio]?|s|days?|dni|dan|dneva";

    private BrainDecision? TryTimer(string q, string lang)
    {
        bool mentionsTimer = Regex.IsMatch(q, @"\b(?:timer|countdown|časovnik\w*|casovnik\w*|štoparic\w*|stoparic\w*|odštevaj|odstevaj|odštevanje|odstevanje|minutnik\w*)\b");
        bool startLike = Regex.IsMatch(q, @"^(?:wake me(?: up)?|zbudi me|count down|odštej|odstej)\s+(?:in|čez|cez|za)\b")
            // "Nastavi časovnik za 5 minut" with the noun misheard ("Nastavice sa onik za 5 minut", "set a time for 5 minutes").
            || Regex.IsMatch(SpokenNumbers.Replace(q), @"^(?:nastav\w*|set)\s+(?:\S+\s+){0,3}(?:za|na|for)\s+\d+\s+(?:minut\w*|sekund\w*|ur[aeio]?|minutes?|seconds?|hours?)$");
        if (!mentionsTimer && !startLike) return null;
        if (!TryParseDuration(q, out var dur) || dur.TotalSeconds < 1)
        {
            if (!mentionsTimer) return null;
            return Reply(Sl(lang) ? "Za koliko časa? Recimo: nastavi časovnik na 5 minut." : "For how long? Say for example: set a timer for 5 minutes.", lang);
        }
        if (dur > TimeSpan.FromDays(7)) dur = TimeSpan.FromDays(7);

        string pretty = FormatDuration(dur, lang);
        Schedule(new ScheduledItem
        {
            Kind = ItemKind.Timer, Due = DateTimeOffset.Now + dur, Lang = lang,
            Label = pretty, DurationSeconds = dur.TotalSeconds
        });
        return Reply(Sl(lang) ? $"Časovnik nastavljen na {pretty}." : $"Timer set for {pretty}.", lang);
    }

    private BrainDecision? TryAlarm(string q, string lang)
    {
        if (!Regex.IsMatch(q, @"\b(?:alarm\w*|budilk\w*|wake me up|wake me|zbudi me|bujenje)\b")) return null;
        // "wake me up in 20 minutes" / "alarm for 30 minutes" / "budilka čez pol ure" is relative.
        string qn = SpokenNumbers.Replace(q);
        if (Regex.IsMatch(qn, @"\b(?:in|čez|cez|for|za)\s+(?:\d+(?:\s+and a half)?\s+(?:hours?|hrs?|ur[aeio]?|minutes?|minut[aeio]?|mins?|seconds?|secs?|sekund[aeio]?)\b|half an hour|an hour|pol ure|uro|minuto)"))
        {
            // "wake me up in 20 minutes" / "alarm in 10 minutes" is a timer.
            if (TryParseDuration(q, out var d) && d.TotalSeconds >= 1)
            {
                string pretty = FormatDuration(d, lang);
                Schedule(new ScheduledItem { Kind = ItemKind.Alarm, Due = DateTimeOffset.Now + d, Lang = lang, Label = pretty });
                return Reply(Sl(lang) ? $"Budilka bo zazvonila čez {pretty}." : $"Alarm set for {pretty} from now.", lang);
            }
        }

        if (!TryParseClock(q, out var due, literal24h: true))
        {
            return Reply(Sl(lang) ? "Ob kateri uri? Recimo: nastavi budilko ob 7.30." : "For what time? Say for example: set an alarm for 7:30 AM.", lang);
        }
        Schedule(new ScheduledItem { Kind = ItemKind.Alarm, Due = due, Lang = lang, Label = FormatClock(due, lang) });
        return Reply(Sl(lang)
                ? $"Budilka nastavljena {FormatWhen(due, lang)}."
                : $"Alarm set for {FormatWhen(due, lang)}.", lang);
    }

    private BrainDecision? TryReminder(string q, string lang)
    {
        var lead = Regex.Match(q, @"^(?:remind me|set (?:a )?reminder|create (?:a )?reminder|add (?:a )?reminder|reminder|opomni me|opomni|nastavi opomnik|dodaj opomnik|ustvari opomnik|opomnik|spomni me)\b\s*");
        if (!lead.Success) return null;
        string rest = q[lead.Length..].Trim();
        string restNum = SpokenNumbers.Replace(rest);

        DateTimeOffset? due = null;
        string what = restNum;

        // Relative: "in 10 minutes", "čez 2 uri", "za pol ure"
        var rel = Regex.Match(restNum,
            $@"\b(?:in|čez|cez|za|after)\s+(?<d>(?:\d+\s*(?:and a half\s+)?(?:{DurationUnits})\b(?:\s+(?:and a half|in pol))?(?:\s+(?:and|in)\s+)?)+|half an hour|pol ure|an hour|a minute|uro|minuto)");
        if (rel.Success && TryParseDuration(rel.Groups["d"].Value, out var d) && d.TotalSeconds >= 1)
        {
            due = DateTimeOffset.Now + d;
            what = restNum.Remove(rel.Index, rel.Length);
        }
        else
        {
            var abs = Regex.Match(restNum,
                @"\b(?:(?:tomorrow|jutri)\s+)?(?:at|ob|for|on)\s+(?:half past\s+|quarter past\s+|quarter to\s+|pol\s+|četrt na\s+|cetrt na\s+)?\d{1,2}h?(?:\s+\d{2})?(?:\s*(?:am|pm|a m|p m))?(?:\s+(?:o clock|in the morning|in the afternoon|in the evening|at night|tonight|zjutraj|dopoldne|popoldne|zvečer|zvecer|ponoči|ponoci))?(?:\s+(?:tomorrow|jutri))?|\b(?:tomorrow|jutri)\b|\b(?:tonight|zvečer|zvecer)\b");
            if (abs.Success && TryParseClock(abs.Value, out var at, defaultHourIfMissing: abs.Value.Contains("tonight") || abs.Value.Contains("zve") ? 20 : 9))
            {
                due = at;
                what = restNum.Remove(abs.Index, abs.Length);
            }
        }

        what = Regex.Replace(what, @"\s+", " ").Trim();
        what = Regex.Replace(what, @"^(?:to|that|about|of|da|naj|na|o|glede|za)\s+", "");
        what = Regex.Replace(what, @"\s+(?:to|da|naj)$", "").Trim();

        if (due == null)
        {
            return Reply(Sl(lang)
                ? "Kdaj naj te opomnim? Recimo: opomni me čez 10 minut, da pokličem mamo."
                : "When should I remind you? Say for example: remind me in 10 minutes to call mom.", lang);
        }
        if (what.Length == 0) what = Sl(lang) ? "opomnik" : "your reminder";
        string label = Sl(lang) ? what : SwapPronouns(what);

        Schedule(new ScheduledItem { Kind = ItemKind.Reminder, Due = due.Value, Lang = lang, Label = label });
        return Reply(Sl(lang)
                ? $"Prav, opomnila te bom {FormatWhen(due.Value, lang)}: {label}."
                : $"OK, I'll remind you {FormatWhen(due.Value, lang)}: {label}.", lang);
    }

    private static string SwapPronouns(string s)
    {
        return Regex.Replace(s, @"\b(my|me|i|i m|myself|mine)\b", m => m.Value switch
        {
            "my" => "your", "me" => "you", "i" => "you", "i m" => "you're", "myself" => "yourself", "mine" => "yours", _ => m.Value
        });
    }

    private BrainDecision? TryCancel(string q, string lang)
    {
        var m = Regex.Match(q, @"^(?:cancel|stop|delete|remove|clear|turn off|dismiss|prekliči|preklici|ustavi|izbriši|izbrisi|odstrani|izklopi|pobriši|pobrisi)\s+(?:the |my |all |all my |all the |vse |vsi |moje |moj |mojo |ta |to )?(?<what>timers?|alarms?|reminders?|everything|časovnik\w*|casovnik\w*|budilk\w*|alarm\w*|opomnik\w*|vse)$");
        if (!m.Success) return null;
        string w = m.Groups["what"].Value;
        ItemKind? kind =
            Regex.IsMatch(w, @"^(?:timer|časovnik|casovnik)") ? ItemKind.Timer :
            Regex.IsMatch(w, @"^(?:alarm|budilk)") ? ItemKind.Alarm :
            Regex.IsMatch(w, @"^(?:reminder|opomnik)") ? ItemKind.Reminder : null;

        int removed;
        lock (_lock)
        {
            removed = _items.RemoveAll(i => kind == null || i.Kind == kind);
        }
        Save();
        string what = kind switch
        {
            ItemKind.Timer => Sl(lang) ? "časovnikov" : "timers",
            ItemKind.Alarm => Sl(lang) ? "budilk" : "alarms",
            ItemKind.Reminder => Sl(lang) ? "opomnikov" : "reminders",
            _ => Sl(lang) ? "ničesar nastavljenega" : "anything set"
        };
        if (removed == 0)
            return Reply(Sl(lang) ? $"Nimaš {what}." : $"You don't have {what}.", lang);
        return Reply(Sl(lang)
            ? (removed == 1 ? "Preklicano." : $"Preklicano: {removed}.")
            : (removed == 1 ? "Cancelled." : $"Cancelled {removed} {(kind == null ? "items" : what)}."), lang);
    }

    private BrainDecision? TryListScheduled(string q, string lang)
    {
        if (!Regex.IsMatch(q, @"^(?:what are my|what|show|list|show me|read|which)\s+(?:my |the )?(?:reminders|alarms|timers)(?: do i have| are set| are there)?$|^(?:do i have any )(?:reminders|alarms|timers)$|^(?:kateri |kakšni |kaksni |katere |kaj so |pokaži |pokazi |preberi )?(?:moji |moje )?(?:opomniki|opomnike|budilke|časovniki|casovniki)(?: imam| so nastavljeni| so nastavljene| imam nastavljene)?$|^kaj imam nastavljeno$"))
            return null;

        List<ScheduledItem> items;
        lock (_lock) items = _items.OrderBy(i => i.Due).ToList();
        if (items.Count == 0)
            return Reply(Sl(lang) ? "Nimaš nastavljenih opomnikov, budilk ali časovnikov." : "You have no reminders, alarms or timers set.", lang);

        var parts = items.Take(5).Select(i => i.Kind switch
        {
            ItemKind.Timer => Sl(lang) ? $"časovnik, še {FormatDuration(i.Due - DateTimeOffset.Now, lang)}" : $"a timer with {FormatDuration(i.Due - DateTimeOffset.Now, lang)} left",
            ItemKind.Alarm => Sl(lang) ? $"budilka {FormatWhen(i.Due, lang)}" : $"an alarm {FormatWhen(i.Due, lang)}",
            _ => Sl(lang) ? $"{FormatWhen(i.Due, lang)}: {i.Label}" : $"{FormatWhen(i.Due, lang)}: {i.Label}"
        });
        string list = string.Join("; ", parts);
        return Reply(Sl(lang) ? $"Nastavljeno imaš: {list}." : $"You have: {list}.", lang);
    }

    private BrainDecision? TryTimeLeft(string q, string lang)
    {
        if (!Regex.IsMatch(q, @"^(?:how much time(?: is)? left|how long left|how much longer|how long is left|time left|how much time is left on (?:the |my )?timer|koliko časa (?:je )?(?:še )?(?:ostalo|ostane)|koliko casa (?:je )?(?:se )?(?:ostalo|ostane)|koliko še|koliko se|koliko še manjka|koliko je še)$"))
            return null;
        ScheduledItem? next;
        lock (_lock) next = _items.Where(i => i.Kind != ItemKind.Reminder).OrderBy(i => i.Due).FirstOrDefault();
        if (next == null) return Reply(Sl(lang) ? "Ni aktivnega časovnika." : "There's no timer running.", lang);
        var left = next.Due - DateTimeOffset.Now;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        return Reply(Sl(lang) ? $"Še {FormatDuration(left, lang)}." : $"{FormatDuration(left, lang)} left.", lang);
    }

    private void Schedule(ScheduledItem item)
    {
        lock (_lock) _items.Add(item);
        Save();
    }

    /// <summary>Snapshot of pending timers / alarms / reminders (for tests and the UI).</summary>
    public IReadOnlyList<ScheduledItem> Pending { get { lock (_lock) return _items.OrderBy(i => i.Due).ToList(); } }

    private void Tick()
    {
        List<ScheduledItem> due;
        lock (_lock)
        {
            var now = DateTimeOffset.Now;
            due = _items.Where(i => i.Due <= now).ToList();
            _items.RemoveAll(i => i.Due <= now);
        }
        Save();
        foreach (var item in due)
        {
            bool late = DateTimeOffset.Now - item.Due > TimeSpan.FromMinutes(2);
            string text = item.Kind switch
            {
                ItemKind.Timer => Sl(item.Lang)
                    ? $"Čas je potekel! Časovnik za {item.Label} je končan."
                    : $"Time's up! Your {item.Label} timer is done.",
                ItemKind.Alarm => Sl(item.Lang)
                    ? $"Budilka! Ura je {DateTime.Now:H.mm}."
                    : $"Wake up! It's {DateTime.Now.ToString("h:mm tt", CultureInfo.GetCultureInfo("en-US"))}.",
                _ => Sl(item.Lang)
                    ? $"{(late ? "Zamujen opomnik" : "Opomnik")}: {item.Label}."
                    : $"{(late ? "Missed reminder" : "Reminder")}: {item.Label}."
            };
            try { Announce?.Invoke(text, item.Lang, true); } catch { }
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_storePath)) return;
            var list = JsonSerializer.Deserialize<List<ScheduledItem>>(File.ReadAllText(_storePath));
            if (list == null) return;
            var cutoff = DateTimeOffset.Now - TimeSpan.FromHours(12);
            lock (_lock) _items.AddRange(list.Where(i => i.Due > cutoff && i.Kind != ItemKind.Timer || i.Due > DateTimeOffset.Now));
        }
        catch { }
    }

    private void Save()
    {
        try
        {
            List<ScheduledItem> snapshot;
            lock (_lock) snapshot = _items.ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(_storePath)!);
            File.WriteAllText(_storePath, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
        Reschedule();
    }

    // ---------- duration / clock parsing & formatting ----------

    public static bool TryParseDuration(string text, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        string s = SpokenNumbers.Replace(text);
        s = Regex.Replace(s, @"\b(?:half an hour|half hour|pol ure|pol urce)\b", "30 minutes");
        s = Regex.Replace(s, @"\b(?:an hour and a half|uro in pol)\b", "90 minutes");
        s = Regex.Replace(s, @"\b(?:an?|eno|en)\s+(?=(?:hour|minute|second|day)s?\b)", "1 ");
        s = Regex.Replace(s, @"(?<!\d\s)\b(uro|minuto|sekundo)\b", "1 $1");

        double total = 0;
        bool any = false;
        foreach (Match m in Regex.Matches(s, $@"(?<n>\d+(?:\.\d+)?)(?<h1>\s+and a half)?\s*(?<u>{DurationUnits})\b(?<h2>\s+(?:and a half|in pol))?"))
        {
            double n = double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
            if (m.Groups["h1"].Success || m.Groups["h2"].Success) n += 0.5;
            string u = m.Groups["u"].Value;
            double unit =
                Regex.IsMatch(u, @"^(?:hours?|hrs?|ur[aeio]?|h)$") ? 3600 :
                Regex.IsMatch(u, @"^(?:minutes?|minut[aeio]?|mins?|min)$") ? 60 :
                Regex.IsMatch(u, @"^(?:days?|dni|dan|dneva)$") ? 86400 : 1;
            total += n * unit;
            any = true;
        }
        if (!any) return false;
        result = TimeSpan.FromSeconds(total);
        return true;
    }

    /// <summary>Parses "7", "7 30", "7:30 pm", "ob pol osmih", "half past seven", "noon", "tomorrow at 9" into the next future moment.</summary>
    /// <param name="literal24h">Alarms: "6.45" means 06:45 (24-hour clock), not the next 6:45 that comes up.</param>
    public static bool TryParseClock(string text, out DateTimeOffset due, int? defaultHourIfMissing = null, bool literal24h = false)
    {
        due = default;
        string s = SpokenNumbers.Replace(SpeechText.Normalize(text));
        var now = DateTime.Now;
        bool tomorrow = Regex.IsMatch(s, @"\b(?:tomorrow|jutri)\b");

        int hour = -1, minute = 0;
        bool? pm = null;

        if (Regex.IsMatch(s, @"\b(?:noon|midday|poldne|opoldne)\b")) { hour = 12; pm = null; }
        else if (Regex.IsMatch(s, @"\b(?:midnight|polnoč|polnoc|opolnoči|opolnoci)\b")) { hour = 0; }
        else
        {
            var m = Regex.Match(s, @"\b(?:(?<hp>half past)|(?<qp>quarter past)|(?<qt>quarter to)|(?<pol>pol)|(?<cn>tri četrt na|tri cetrt na)|(?<cq>četrt na|cetrt na))?\s*(?<h>\d{1,2})h?(?:\s+(?<m>\d{2}))?(?:\s*(?<ap>am|pm|a m|p m))?\b");
            // Prefer the number that follows at/ob/for.
            var anchored = Regex.Match(s, @"\b(?:at|ob|for|on|to|until|do|na)\s+(?:(?<hp>half past)|(?<qp>quarter past)|(?<qt>quarter to)|(?<pol>pol)|(?<cn>tri četrt na|tri cetrt na)|(?<cq>četrt na|cetrt na))?\s*(?<h>\d{1,2})h?(?:\s+(?<m>\d{2}))?(?:\s*(?<ap>am|pm|a m|p m))?\b");
            if (anchored.Success) m = anchored;
            if (m.Success)
            {
                hour = int.Parse(m.Groups["h"].Value);
                if (m.Groups["m"].Success) minute = int.Parse(m.Groups["m"].Value);
                if (m.Groups["hp"].Success) minute = 30;
                else if (m.Groups["qp"].Success) minute = 15;
                else if (m.Groups["qt"].Success) { hour -= 1; minute = 45; }
                else if (m.Groups["pol"].Success) { hour -= 1; minute = 30; }      // "pol osmih" = 7:30
                else if (m.Groups["cn"].Success) { hour -= 1; minute = 45; }       // "tri četrt na osem" = 7:45
                else if (m.Groups["cq"].Success) { hour -= 1; minute = 15; }       // "četrt na osem" = 7:15
                if (hour < 0) hour += 12;
                if (m.Groups["ap"].Success) pm = m.Groups["ap"].Value.StartsWith("p");
            }
            else if (defaultHourIfMissing.HasValue && (tomorrow || Regex.IsMatch(s, @"\b(?:tonight|zvečer|zvecer)\b")))
            {
                hour = defaultHourIfMissing.Value;
            }
        }
        if (hour < 0 || hour > 23 || minute > 59) return false;

        if (pm == null)
        {
            if (Regex.IsMatch(s, @"\b(?:in the afternoon|in the evening|at night|tonight|this evening|popoldne|zvečer|zvecer|ponoči|ponoci)\b")) pm = hour < 12 && !(hour <= 4 && Regex.IsMatch(s, @"\b(?:ponoči|ponoci|at night)\b"));
            else if (Regex.IsMatch(s, @"\b(?:in the morning|this morning|zjutraj|dopoldne)\b")) pm = false;
        }
        if (pm == true && hour < 12) hour += 12;
        if (pm == false && hour == 12) hour = 0;

        var day = now.Date.AddDays(tomorrow ? 1 : 0);
        var candidate = day.AddHours(hour).AddMinutes(minute);
        if (!tomorrow && pm == null && hour <= 12 && !literal24h)
        {
            // Ambiguous "at 7": take the next 7 o'clock (7:00 or 19:00) that is still ahead.
            var alt = hour == 12 ? candidate.AddHours(-12) : candidate.AddHours(12);
            var options = new[] { candidate, alt, candidate.AddDays(1) }.Where(c => c > now).OrderBy(c => c);
            candidate = options.First();
        }
        else if (candidate <= now) candidate = candidate.AddDays(1);

        due = new DateTimeOffset(candidate);
        return true;
    }

    private static string FormatClock(DateTimeOffset t, string lang) =>
        Sl(lang) ? t.ToString("H.mm", CultureInfo.InvariantCulture) : t.ToString("h:mm tt", CultureInfo.GetCultureInfo("en-US"));

    private static string FormatWhen(DateTimeOffset t, string lang)
    {
        var span = t - DateTimeOffset.Now;
        if (span < TimeSpan.FromHours(1) && span > TimeSpan.Zero)
            return Sl(lang) ? $"čez {FormatDuration(span, lang)}" : $"in {FormatDuration(span, lang)}";
        bool isTomorrow = t.Date == DateTime.Today.AddDays(1);
        bool isToday = t.Date == DateTime.Today;
        string clock = FormatClock(t, lang);
        if (Sl(lang)) return isToday ? $"ob {clock}" : isTomorrow ? $"jutri ob {clock}" : $"{t.ToString("dddd", Culture(lang))} ob {clock}";
        return isToday ? $"at {clock}" : isTomorrow ? $"tomorrow at {clock}" : $"{t.ToString("dddd", Culture(lang))} at {clock}";
    }

    public static string FormatDuration(TimeSpan d, string lang)
    {
        if (d.TotalSeconds < 1) d = TimeSpan.FromSeconds(1);
        int days = (int)d.TotalDays, hours = d.Hours, minutes = d.Minutes, seconds = d.Seconds;
        if (d.TotalMinutes >= 2) { seconds = 0; if (d.Seconds >= 30) { minutes++; if (minutes == 60) { minutes = 0; hours++; } } }
        var parts = new List<string>();
        if (Sl(lang))
        {
            if (days > 0) parts.Add(SlCount(days, "dan", "dneva", "dni", "dni"));
            if (hours > 0) parts.Add(SlCount(hours, "uro", "uri", "ure", "ur"));
            if (minutes > 0) parts.Add(SlCount(minutes, "minuto", "minuti", "minute", "minut"));
            if (seconds > 0) parts.Add(SlCount(seconds, "sekundo", "sekundi", "sekunde", "sekund"));
            return JoinList(parts, " in ");
        }
        if (days > 0) parts.Add(EnCount(days, "day"));
        if (hours > 0) parts.Add(EnCount(hours, "hour"));
        if (minutes > 0) parts.Add(EnCount(minutes, "minute"));
        if (seconds > 0) parts.Add(EnCount(seconds, "second"));
        return JoinList(parts, " and ");
    }

    private static string JoinList(List<string> parts, string lastSep) =>
        parts.Count <= 1 ? string.Concat(parts) : string.Join(", ", parts.Take(parts.Count - 1)) + lastSep + parts[^1];

    private static string EnCount(long n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")}";

    /// <summary>Slovenian number agreement: 1 / 2 / 3-4 / 5+ (by the last two digits).</summary>
    public static string SlCount(long n, string one, string two, string few, string many) => $"{n} {SlForm(n, one, two, few, many)}";
    public static string SlForm(long n, string one, string two, string few, string many)
    {
        long r = Math.Abs(n) % 100;
        return r == 1 ? one : r == 2 ? two : r is 3 or 4 ? few : many;
    }

    // =====================================================================================================
    // CALCULATOR
    // =====================================================================================================

    private static BrainDecision? TryCalculator(string raw, string lang, bool requireTrigger)
    {
        if (!TryCalculate(raw, lang, requireTrigger, out string pretty, out double value)) return null;
        string result = FormatNumber(value, lang);
        return Reply(Sl(lang) ? $"To je {result}." : $"That's {result}.", lang, banner: $"{pretty} = {result}");
    }

    public static bool TryCalculate(string raw, string lang, bool requireTrigger, out string pretty, out double value)
    {
        pretty = ""; value = 0;
        string s = (raw ?? "").ToLowerInvariant().Trim();
        s = Regex.Replace(s, @"^[\s,.!?]*(?:hey pilot|pilot|ok|okay|okej)[\s,]+", "");
        var trig = Regex.Match(s, @"^(?:what is|what's|whats|how much is|how much are|calculate|compute|solve|work out|koliko je|koliko so|koliko znaša|koliko znasa|koliko pride|izračunaj|izracunaj|izračunaj mi|izracunaj mi|koliko)\b[\s,:]*");
        if (trig.Success) s = s[trig.Length..];
        else if (requireTrigger) return false;

        s = Regex.Replace(s, @"[?!]+$|\.\s*$", "").Trim();
        s = Regex.Replace(s, @"\s*(?:=|equals|is equal to|je enako|enako)\s*$", "");

        // Decimal / thousands separators. Slovenian: 1.000,5 ; English: 1,000.5
        if (Sl(lang))
        {
            s = Regex.Replace(s, @"(?<=\d)\.(?=\d{3}(?!\d))", "");
            s = Regex.Replace(s, @"(?<=\d),(?=\d)", ".");
        }
        else
        {
            s = Regex.Replace(s, @"(?<=\d),(?=\d{3}(?!\d))", "");
            s = Regex.Replace(s, @"(?<=\d),(?=\d)", ".");
        }

        var ops = new (string pattern, string token)[]
        {
            (@"\bthe square root of\b|\bsquare root of\b|\bkvadratni koren iz\b|\bkvadratni koren od\b|\bkvadratni koren\b|\bkoren iz\b|\bkoren od\b|\bkoren\b|\bsquare root\b|√", " sqrt "),
            (@"\bmultiplied by\b|\btimes\b|\bkrat\b|\bpomnoženo z\b|\bpomnozeno z\b|\bpomnoženo s\b|×|\*", " * "),
            (@"\bdivided by\b|\bdeljeno z\b|\bdeljeno s\b|\bdeljeno\b|\bdeli z\b|\bover\b|÷|/", " / "),
            (@"\bto the power of\b|\bna potenco\b|\^", " ^ "),
            (@"\bsquared\b|\bna kvadrat\b", " ^ 2 "),
            (@"\bcubed\b|\bna kub\b", " ^ 3 "),
            (@"\bpercent of\b|\bper cent of\b|\bodstotkov od\b|\bodstotka od\b|\bodstotke od\b|\bodstotek od\b|\bodstotki od\b|\bprocentov od\b|%\s*of\b|%\s*od\b", " pctof "),
            (@"\bpercent\b|\bper cent\b|\bodstotkov\b|\bodstotka\b|\bodstotek\b|\bodstotki\b|\bprocentov\b|%", " pct "),
            (@"\bplus\b|\+", " + "),
            (@"\bminus\b|−|–", " - "),
            (@"\bopen bracket\b|\boklepaj\b", " ( "),
            (@"\bclose bracket\b|\bzaklepaj\b", " ) "),
        };
        foreach (var (p, t) in ops) s = Regex.Replace(s, p, t);
        s = Regex.Replace(s, @"(?<=\d)\s*x\s*(?=\d)", " * ");
        s = Regex.Replace(s, @"(?<=[\d\s])-(?=\d)", " - ");
        s = Regex.Replace(s, @"\b(?:the|of|od|and|in)\b", " ");
        s = SpokenNumbers.Replace(Regex.Replace(s, @"\s+", " ").Trim());

        var tokens = Regex.Matches(s, @"\d+(?:\.\d+)?|pctof|pct|sqrt|[-+*/^()]|\S+").Select(m => m.Value).ToList();
        if (tokens.Count == 0) return false;
        if (tokens.Any(t => !Regex.IsMatch(t, @"^(?:\d+(?:\.\d+)?|pctof|pct|sqrt|[-+*/^()])$"))) return false;
        if (!tokens.Any(t => Regex.IsMatch(t, @"^(?:pctof|pct|sqrt|[+*/^]|-)$"))) return false;
        if (!tokens.Any(t => char.IsDigit(t[0]))) return false;
        // A bare negative number ("-5") is not a calculation.
        if (tokens.Count == 2 && tokens[0] == "-") return false;

        try
        {
            int pos = 0;
            value = ParseExpr(tokens, ref pos);
            if (pos != tokens.Count || double.IsNaN(value) || double.IsInfinity(value)) return false;
        }
        catch { return false; }

        pretty = string.Join(" ", tokens).Replace("pctof", "% of").Replace(" pct", "%").Replace("sqrt ", "√").Replace("*", "×").Replace("/", "÷");
        if (Sl(lang)) pretty = pretty.Replace("% of", "% od").Replace('.', ',');
        return true;
    }

    private static double ParseExpr(List<string> t, ref int p)
    {
        double v = ParseTerm(t, ref p);
        while (p < t.Count && (t[p] == "+" || t[p] == "-"))
        {
            string op = t[p++];
            double r = ParseTerm(t, ref p);
            v = op == "+" ? v + r : v - r;
        }
        return v;
    }

    private static double ParseTerm(List<string> t, ref int p)
    {
        double v = ParsePower(t, ref p);
        while (p < t.Count && (t[p] == "*" || t[p] == "/" || t[p] == "pctof"))
        {
            string op = t[p++];
            double r = ParsePower(t, ref p);
            v = op == "*" ? v * r : op == "/" ? v / r : v / 100.0 * r;
        }
        return v;
    }

    private static double ParsePower(List<string> t, ref int p)
    {
        double b = ParseUnary(t, ref p);
        if (p < t.Count && t[p] == "^")
        {
            p++;
            double e = ParsePower(t, ref p);
            return Math.Pow(b, e);
        }
        return b;
    }

    private static double ParseUnary(List<string> t, ref int p)
    {
        if (p < t.Count && t[p] == "-") { p++; return -ParseUnary(t, ref p); }
        if (p < t.Count && t[p] == "+") { p++; return ParseUnary(t, ref p); }
        if (p < t.Count && t[p] == "sqrt") { p++; return Math.Sqrt(ParseUnary(t, ref p)); }
        double v = ParsePrimary(t, ref p);
        while (p < t.Count && t[p] == "pct") { p++; v /= 100.0; }
        return v;
    }

    private static double ParsePrimary(List<string> t, ref int p)
    {
        if (p >= t.Count) throw new FormatException();
        if (t[p] == "(")
        {
            p++;
            double v = ParseExpr(t, ref p);
            if (p >= t.Count || t[p] != ")") throw new FormatException();
            p++;
            return v;
        }
        double n = double.Parse(t[p++], CultureInfo.InvariantCulture);
        return n;
    }

    public static string FormatNumber(double v, string lang)
    {
        double r = Math.Abs(v) >= 1 ? Math.Round(v, 2) : Math.Round(v, 4);
        if (Math.Abs(r) >= 1e15) return v.ToString("0.###e+0", Culture(lang));
        return r.ToString("#,0.####", Culture(lang));
    }

    // =====================================================================================================
    // UNIT CONVERSION
    // =====================================================================================================

    private sealed record UnitDef(string Key, string Cat, double Factor, double Offset, Regex Pattern, string EnOne, string EnMany, string[] SlForms, string Symbol);

    private static UnitDef U(string key, string cat, double factor, string pattern, string enOne, string enMany, string sl, string symbol, double offset = 0) =>
        new(key, cat, factor, offset, new Regex($"^(?:{pattern})$", RegexOptions.Compiled), enOne, enMany, sl.Split('|'), symbol);

    private static readonly UnitDef[] Units =
    {
        // length (m)
        U("mm","len",0.001,@"millimet(?:er|re)s?|milimet(?:er|ra|rov|re|ri)|mm","millimeter","millimeters","milimeter|milimetra|milimetre|milimetrov","mm"),
        U("cm","len",0.01,@"centimet(?:er|re)s?|centimet(?:er|ra|rov|re|ri)|cm","centimeter","centimeters","centimeter|centimetra|centimetre|centimetrov","cm"),
        U("m","len",1,@"met(?:er|re)s?|met(?:er|ra|rov|re|ri)|m","meter","meters","meter|metra|metre|metrov","m"),
        U("km","len",1000,@"kilomet(?:er|re)s?|kilomet(?:er|ra|rov|re|ri)|km|kilometrih","kilometer","kilometers","kilometer|kilometra|kilometre|kilometrov","km"),
        U("in","len",0.0254,@"inch(?:es)?|in|palec|palc(?:a|ev|i|e)|col(?:ov|a|i|e)?","inch","inches","palec|palca|palce|palcev","in"),
        U("ft","len",0.3048,@"foot|feet|ft|[cč]ev(?:elj|lja|ljev|lji|lje)","foot","feet","čevelj|čevlja|čevlje|čevljev","ft"),
        U("yd","len",0.9144,@"yards?|yd|jard(?:ov|a|i|e)?","yard","yards","jard|jarda|jarde|jardov","yd"),
        U("mi","len",1609.344,@"miles?|mi|milj(?:a|e|i|o)?","mile","miles","miljo|milji|milje|milj","mi"),
        // mass (kg)
        U("g","mass",0.001,@"grams?|gram(?:ov|a|i|e)?|g","gram","grams","gram|grama|grame|gramov","g"),
        U("kg","mass",1,@"kilograms?|kilogram(?:ov|a|i|e)?|kilos?|kil[ao]?|kg","kilogram","kilograms","kilogram|kilograma|kilograme|kilogramov","kg"),
        U("lb","mass",0.45359237,@"pounds?|lbs?|funt(?:ov|a|i|e)?","pound","pounds","funt|funta|funte|funtov","lb"),
        U("oz","mass",0.028349523125,@"ounces?|oz|un[cč](?:a|e|i|o)?|unč|unc","ounce","ounces","unčo|unči|unče|unč","oz"),
        U("t","mass",1000,@"tons?|tonnes?|ton(?:a|e|i|o)?","ton","tons","tono|toni|tone|ton","t"),
        // volume (l)
        U("ml","vol",0.001,@"millilit(?:er|re)s?|mililit(?:er|ra|rov|re|ri)|ml","milliliter","milliliters","mililiter|mililitra|mililitre|mililitrov","ml"),
        U("l","vol",1,@"lit(?:er|re)s?|lit(?:er|ra|rov|re|ri)|l","liter","liters","liter|litra|litre|litrov","l"),
        U("gal","vol",3.785411784,@"gallons?|galon(?:ov|a|i|e)?|gal","gallon","gallons","galono|galoni|galone|galon","gal"),
        U("cup","vol",0.2365882365,@"cups?|skodelic(?:a|e|i|o)?|skodelic","cup","cups","skodelico|skodelici|skodelice|skodelic","cup"),
        // temperature (°C)
        U("c","temp",1,@"celsius|centigrade|celzij(?:a|u|ev)?|c","degree Celsius","degrees Celsius","stopinjo Celzija|stopinji Celzija|stopinje Celzija|stopinj Celzija","°C"),
        U("f","temp",5.0/9.0,@"fahrenheit|fahrenheita|farenhajt(?:a|ov)?|f","degree Fahrenheit","degrees Fahrenheit","stopinjo Fahrenheita|stopinji Fahrenheita|stopinje Fahrenheita|stopinj Fahrenheita","°F",-32*5.0/9.0),
        U("k","temp",1,@"kelvin(?:a|ov|i|s)?|k","kelvin","kelvins","kelvin|kelvina|kelvine|kelvinov","K",-273.15),
        // speed (m/s)
        U("kmh","speed",1/3.6,@"kilomet(?:er|re)s? (?:per|an|a) hour|kilomet(?:er|ra|rov|re|ri)? na uro|km h|kmh|km na uro|kph","kilometer per hour","kilometers per hour","kilometer na uro|kilometra na uro|kilometre na uro|kilometrov na uro","km/h"),
        U("mph","speed",0.44704,@"miles? (?:per|an|a) hour|milj(?:a|e|i|o)? na uro|mph","mile per hour","miles per hour","miljo na uro|milji na uro|milje na uro|milj na uro","mph"),
        U("ms","speed",1,@"met(?:er|re)s? (?:per|a) second|met(?:er|ra|rov|re|ri)? na sekundo|m s","meter per second","meters per second","meter na sekundo|metra na sekundo|metre na sekundo|metrov na sekundo","m/s"),
        U("kn","speed",0.514444,@"knots?|vozl(?:ov|a|i|e)?|vozel","knot","knots","vozel|vozla|vozle|vozlov","kn"),
        // time (s)
        U("s","time",1,@"seconds?|secs?|sekund(?:a|e|i|o)?|sekund","second","seconds","sekundo|sekundi|sekunde|sekund","s"),
        U("min","time",60,@"minutes?|mins?|minut(?:a|e|i|o)?|minut|min","minute","minutes","minuto|minuti|minute|minut","min"),
        U("h","time",3600,@"hours?|hrs?|ur(?:a|e|i|o)?|h","hour","hours","uro|uri|ure|ur","h"),
        U("day","time",86400,@"days?|dni|dan|dneva|dnevi|dnevov","day","days","dan|dneva|dni|dni","d"),
        U("week","time",604800,@"weeks?|ted(?:en|na|nov|ni|ne)","week","weeks","teden|tedna|tedne|tednov","wk"),
        U("year","time",31557600,@"years?|let|leto|leti|leta","year","years","leto|leti|leta|let","yr"),
    };

    private static UnitDef? FindUnit(string phrase)
    {
        string p = Regex.Replace(phrase, @"\b(?:degrees?|stopinj\w*|a|an|one|the|v|in)\b", " ");
        p = Regex.Replace(p, @"\s+", " ").Trim();
        if (p.Length == 0) return null;
        var hit = Units.FirstOrDefault(u => u.Pattern.IsMatch(p));
        if (hit != null) return hit;
        // Slovenian locative after "v": "v miljah", "v centimetrih", "v stopinjah celzija" → genitive plural.
        string loc = string.Join(' ', p.Split(' ').Select(w =>
            w.EndsWith("ih") && w.Length > 4 ? w[..^2] + "ov" :
            w.EndsWith("ah") && w.Length > 3 ? w[..^2] : w));
        return Units.FirstOrDefault(u => u.Pattern.IsMatch(loc));
    }

    private static BrainDecision? TryConversion(string raw, string q, string lang)
    {
        if (!TryConvert(raw, lang, out double amount, out var from, out double result, out var to)) return null;
        string a = FormatNumber(amount, lang), r = FormatNumber(result, lang);
        string text = Sl(lang)
            ? $"{a} {SlUnit(from, amount)} je {r} {SlUnit(to, result)}."
            : $"{a} {(Math.Abs(amount - 1) < 1e-9 ? from.EnOne : from.EnMany)} is {r} {(Math.Abs(result - 1) < 1e-9 ? to.EnOne : to.EnMany)}.";
        return Reply(text, lang, banner: $"{a} {from.Symbol} = {r} {to.Symbol}");
    }

    private static string SlUnit(UnitDef u, double v)
    {
        bool whole = Math.Abs(v - Math.Round(v)) < 1e-9;
        long n = whole ? (long)Math.Round(v) : 5;
        return SlForm(n, u.SlForms[0], u.SlForms[1], u.SlForms[2], u.SlForms[3]);
    }

    private static bool TryConvert(string raw, string lang, out double amount, out UnitDef from, out double result, out UnitDef to)
    {
        amount = 0; result = 0; from = to = Units[0];
        string s = (raw ?? "").ToLowerInvariant();
        if (Sl(lang)) s = Regex.Replace(s, @"(?<=\d),(?=\d)", ".");
        else s = Regex.Replace(s, @"(?<=\d),(?=\d{3}(?!\d))", "");
        s = Regex.Replace(s, @"(?<=\d)\s*°\s*", " ");
        s = Regex.Replace(s, @"(?<=\d)(?=[a-zčšž])", " ");          // "5km" → "5 km"
        s = Regex.Replace(s, @"km/h", "kmh");
        s = Regex.Replace(s, @"m/s", "m s");
        s = Regex.Replace(s, @"(?<!\d)\.|\.(?!\d)", " ");
        s = Regex.Replace(s, @"[^\p{L}\d\.\s-]", " ");
        s = SpokenNumbers.Replace(Regex.Replace(s, @"\s+", " ").Trim());
        s = StripLead(s);

        const string Num = @"-?\d+(?:\.\d+)?";
        // A: "convert 5 km to miles", "koliko je 100 f v celzija", "5 kilometers in miles"
        var a = Regex.Match(s, $@"^(?:convert|change|pretvori|spremeni|what is|what s|whats|how much is|how many is|koliko je|koliko so|koliko)?\s*(?<n>{Num})\s+(?<rest>.+)$");
        if (a.Success)
        {
            var words = a.Groups["rest"].Value.Split(' ');
            for (int i = 1; i < words.Length; i++)
            {
                if (words[i] is not ("to" or "in" or "into" or "as" or "v" or "na" or "u")) continue;
                var f = FindUnit(string.Join(' ', words[..i]));
                var t = FindUnit(string.Join(' ', words[(i + 1)..]));
                if (f != null && t != null && f.Cat == t.Cat && f.Key != t.Key)
                {
                    amount = double.Parse(a.Groups["n"].Value, CultureInfo.InvariantCulture);
                    from = f; to = t;
                    result = ConvertValue(amount, f, t);
                    return true;
                }
            }
        }

        // B: "how many cm in an inch", "how many feet are in 3 meters"
        var b = Regex.Match(s, $@"^how (?:many|much) (?<to>.+?) (?:are there in|is there in|are in|is in|in|are|is|make|makes|equals?) (?:a |an |one )?(?<n>{Num})?\s*(?<from>.+)$");
        // C: "koliko centimetrov ima en palec", "koliko milj je 10 km"
        var c = Regex.Match(s, $@"^koliko (?<to>.+?) (?:je|ima|gre|je v|ima v|gre v|je to|meri|znese|znaša|znasa) (?:v |na )?(?<n>{Num})?\s*(?<from>.+)$");
        foreach (var m in new[] { b, c })
        {
            if (!m.Success) continue;
            var t = FindUnit(m.Groups["to"].Value);
            var f = FindUnit(m.Groups["from"].Value);
            if (f == null || t == null || f.Cat != t.Cat || f.Key == t.Key) continue;
            amount = m.Groups["n"].Success ? double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : 1;
            from = f; to = t;
            result = ConvertValue(amount, f, t);
            return true;
        }
        return false;
    }

    private static double ConvertValue(double v, UnitDef from, UnitDef to)
    {
        double baseVal = v * from.Factor + from.Offset;
        return (baseVal - to.Offset) / to.Factor;
    }

    // =====================================================================================================
    // WEATHER (Open-Meteo, free & keyless; only the city name is sent)
    // =====================================================================================================

    private BrainDecision? TrySetHomeCity(string q, string lang, AppConfig config)
    {
        var m = Regex.Match(q, @"^(?:my city is|my home city is|my location is|i live in|set (?:my )?(?:home )?(?:city|location) to|moje mesto je|moja lokacija je|živim v|zivim v|živim na|zivim na|sem iz|nastavi (?:moje )?mesto na|nastavi lokacijo na)\s+(?<c>.+)$");
        if (!m.Success) return null;
        string city = CityCase(m.Groups["c"].Value.Trim());
        config.AssistantHomeCity = city;
        var d = Reply(Sl(lang) ? $"V redu, tvoje mesto je {city}." : $"Got it, your city is {city}.", lang);
        d.ConfigUpdated = true;
        return d;
    }

    private static readonly Regex WeatherTrigger = new(
        @"\b(?:weather|forecast|temperature outside|how (?:hot|cold|warm) is it|is it (?:hot|cold|raining|snowing)|will it (?:rain|snow|be sunny|be cold|be hot)|is it going to (?:rain|snow)|vreme|vremena|vremenska napoved|vremensko napoved|napoved|bo\b(?:\s+\S+){0,4}?\s+(?:deževalo|dezevalo|snežilo|snezilo|dež|dez|sneg|sonce|sončno|soncno|toplo|mrzlo|lepo vreme)|koliko (?:je )?stopinj|kakšna je temperatura|kaksna je temperatura|kako toplo|kako mrzlo|a dežuje|ali dežuje|dežuje|dezuje)\b",
        RegexOptions.Compiled);

    private BrainDecision? TryWeather(string q, string lang, AppConfig config)
    {
        if (!WeatherTrigger.IsMatch(q)) return null;
        // Don't steal "search for weather ..." / "open weather" etc.
        if (Regex.IsMatch(q, @"^(?:search|google|look up|find|open|launch|poišči|poisci|išči|isci|odpri)\b")) return null;

        int dayOffset = Regex.IsMatch(q, @"\b(?:day after tomorrow|pojutrišnjem|pojutrisnjem)\b") ? 2
            : Regex.IsMatch(q, @"\b(?:tomorrow|jutri)\b") ? 1 : 0;

        string? city = null;
        var cm = Regex.Match(q, @"\b(?:in|for|at|v|na|za|around)\s+(?<c>[\p{L} ]+?)(?:\s+(?:today|tomorrow|now|right now|this week|day after tomorrow|danes|jutri|pojutrišnjem|pojutrisnjem|zdaj|sedaj|ta teden))*$");
        if (cm.Success)
        {
            string c = cm.Groups["c"].Value.Trim();
            // "ali bo jutri v Ljubljani deževalo" → "ljubljani"
            c = Regex.Replace(c, @"(?:\s+(?:deževalo|dezevalo|snežilo|snezilo|dež|dez|sneg|sončno|soncno|toplo|mrzlo|oblačno|oblacno|rain|snow|like|be like))+$", "").Trim();
            if (c.Length > 0 &&!Regex.IsMatch(c, @"^(?:the morning|the evening|the afternoon|tonight|weekend|the weekend|today|tomorrow|now|danes|jutri|zunaj|outside|here|tukaj|my city|my area|uro|pojutrišnjem|pojutrisnjem|vikend)$")
                && !Regex.IsMatch(c, @"\b(?:weather|vreme|rain|dež|dez|stopinj)\b"))
                city = c;
        }
        city ??= string.IsNullOrWhiteSpace(config.AssistantHomeCity) ? DefaultCity() : config.AssistantHomeCity;
        if (string.IsNullOrWhiteSpace(city))
        {
            return Reply(Sl(lang)
                ? "Za katero mesto? Povej na primer: moje mesto je Ljubljana."
                : "Which city? Say for example: my city is London.", lang);
        }

        string cityQuery = city;
        _ = Task.Run(async () =>
        {
            string answer;
            try { answer = await FetchWeatherAsync(cityQuery, dayOffset, lang); }
            catch { answer = Sl(lang) ? "Vremenske napovedi trenutno ne morem dobiti. Preveri internetno povezavo." : "I couldn't reach the weather service. Check your internet connection."; }
            try { Announce?.Invoke(answer, lang, false); } catch { }
        });

        return new BrainDecision
        {
            Handled = true, ActionCategory = "Assistant",
            StatusFeedback = Sl(lang) ? $"Preverjam vreme za {CityCase(city)}…" : $"Checking the weather for {CityCase(city)}…",
        };
    }

    private static string DefaultCity()
    {
        try { return RegionInfo.CurrentRegion.TwoLetterISORegionName.Equals("SI", StringComparison.OrdinalIgnoreCase) ? "Ljubljana" : ""; }
        catch { return ""; }
    }

    private static string CityCase(string c) =>
        string.Join(' ', c.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Length > 0 ? char.ToUpperInvariant(w[0]) + w[1..] : w));

    /// <summary>Slovenian city names arrive in the locative ("v Mariboru", "v Ljubljani", "na Bledu"); try base forms.</summary>
    public static List<string> CityCandidates(string city)
    {
        var list = new List<string>();
        var words = city.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return new List<string> { city };

        static IEnumerable<string> Variants(string w)
        {
            if (w.EndsWith("ah")) yield return w[..^2] + "e";                 // Jesenicah → Jesenice
            if (w.EndsWith("em")) { yield return w[..^2] + "o"; yield return w[..^2] + "a"; }   // Novem → Novo
            if (w.EndsWith("ju")) { yield return w[..^1] + ""; yield return w[..^1] + "e"; }   // Kranju → Kranj, Celju → Celje
            if (w.EndsWith("ru") && w.Length > 3) yield return w[..^2] + "er";  // Kopru → Koper
            if (w.EndsWith("u")) { yield return w[..^1]; yield return w[..^1] + "o"; yield return w[..^1] + "e"; } // Mariboru → Maribor, mestu → mesto
            if (w.EndsWith("i")) { yield return w[..^1] + "a"; yield return w[..^1] + "e"; }    // Ljubljani → Ljubljana
            if (w.EndsWith("ih")) yield return w[..^2] + "i";
        }

        string last = words[^1];
        foreach (var v in Variants(last))
        {
            var copy = words.ToArray();
            copy[^1] = v;
            if (copy.Length > 1) foreach (var v0 in Variants(copy[0]).Take(1)) { var c2 = copy.ToArray(); c2[0] = v0; list.Add(string.Join(' ', c2)); }
            list.Add(string.Join(' ', copy));
        }
        list.Add(city);   // the name as spoken goes last: fuzzy search turns "Kopru" into Vezirköprü (Turkey)
        return list.Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
    }

    private static async Task<string> FetchWeatherAsync(string city, int dayOffset, string lang)
    {
        double lat = 0, lon = 0;
        string name = "";
        var cands = CityCandidates(city);
        // Slovenian speakers mostly ask about Slovenian places: look there first (Koper, Bled, Celje...).
        var attempts = Sl(lang)
            ? cands.Select(c => (c, "&countryCode=SI")).Concat(cands.Select(c => (c, ""))).ToList()
            : cands.Select(c => (c, "")).ToList();
        foreach (var (cand, country) in attempts)
        {
            string url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(cand)}&count=1&format=json&language={(Sl(lang) ? "sl" : "en")}{country}";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            if (doc.RootElement.TryGetProperty("results", out var res) && res.GetArrayLength() > 0)
            {
                var r0 = res[0];
                lat = r0.GetProperty("latitude").GetDouble();
                lon = r0.GetProperty("longitude").GetDouble();
                name = r0.TryGetProperty("name", out var n) ? n.GetString() ?? cand : cand;
                break;
            }
        }
        if (name.Length == 0)
            return Sl(lang) ? $"Ne najdem kraja {CityCase(city)}." : $"I couldn't find a place called {CityCase(city)}.";

        string fUrl = string.Create(CultureInfo.InvariantCulture,
            $"https://api.open-meteo.com/v1/forecast?latitude={lat:0.####}&longitude={lon:0.####}&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=auto&forecast_days=3");
        using var f = JsonDocument.Parse(await Http.GetStringAsync(fUrl));
        var daily = f.RootElement.GetProperty("daily");
        int idx = Math.Min(dayOffset, daily.GetProperty("time").GetArrayLength() - 1);
        int code = daily.GetProperty("weather_code")[idx].GetInt32();
        int tMax = (int)Math.Round(daily.GetProperty("temperature_2m_max")[idx].GetDouble());
        int tMin = (int)Math.Round(daily.GetProperty("temperature_2m_min")[idx].GetDouble());
        int pp = daily.GetProperty("precipitation_probability_max")[idx].ValueKind == JsonValueKind.Number
            ? daily.GetProperty("precipitation_probability_max")[idx].GetInt32() : 0;

        if (dayOffset == 0 && f.RootElement.TryGetProperty("current", out var cur))
        {
            int t = (int)Math.Round(cur.GetProperty("temperature_2m").GetDouble());
            int cCode = cur.GetProperty("weather_code").GetInt32();
            return Sl(lang)
                ? $"{name}: trenutno {SlCount(t, "stopinja", "stopinji", "stopinje", "stopinj")}, {Condition(cCode, lang)}. Danes od {tMin} do {tMax} stopinj, verjetnost padavin {pp} odstotkov."
                : $"{name}: {t} degrees and {Condition(cCode, lang)} right now. Today {tMin} to {tMax} degrees, {pp}% chance of rain.";
        }
        string dayName = dayOffset == 1 ? (Sl(lang) ? "Jutri" : "Tomorrow") : (Sl(lang) ? "Pojutrišnjem" : "The day after tomorrow");
        return Sl(lang)
            ? $"{dayName}, {name}: {Condition(code, lang)}, od {tMin} do {tMax} stopinj, verjetnost padavin {pp} odstotkov."
            : $"{dayName} in {name}: {Condition(code, lang)}, {tMin} to {tMax} degrees, {pp}% chance of rain.";
    }

    private static string Condition(int code, string lang)
    {
        bool sl = Sl(lang);
        return code switch
        {
            0 => sl ? "jasno" : "clear",
            1 => sl ? "pretežno jasno" : "mostly clear",
            2 => sl ? "delno oblačno" : "partly cloudy",
            3 => sl ? "oblačno" : "overcast",
            45 or 48 => sl ? "megla" : "foggy",
            >= 51 and <= 57 => sl ? "rosenje" : "drizzle",
            61 => sl ? "rahel dež" : "light rain",
            63 => sl ? "dež" : "rain",
            65 => sl ? "močan dež" : "heavy rain",
            66 or 67 => sl ? "žled" : "freezing rain",
            71 => sl ? "rahlo sneženje" : "light snow",
            73 => sl ? "sneženje" : "snow",
            75 => sl ? "močno sneženje" : "heavy snow",
            77 => sl ? "zrnat sneg" : "snow grains",
            >= 80 and <= 82 => sl ? "plohe" : "rain showers",
            85 or 86 => sl ? "snežne plohe" : "snow showers",
            95 => sl ? "nevihte" : "thunderstorms",
            96 or 99 => sl ? "nevihte s točo" : "thunderstorms with hail",
            _ => sl ? "spremenljivo" : "changeable"
        };
    }

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("VoxPilot/3.3");
        return h;
    }

    // =====================================================================================================
    // FUN, BATTERY, SMALL TALK
    // =====================================================================================================

    private static readonly string[] JokesEn =
    {
        "I told my computer I needed a break. It went to sleep mode and left me hanging.",
        "Why was the computer cold? It left its Windows open.",
        "My keyboard and I have a lot in common. We both work best when someone presses the right buttons.",
        "Why did the mouse quit? It was tired of being clicked around."
    };
    private static readonly string[] JokesSl =
    {
        "Zakaj je šel računalnik k zdravniku? Ker je staknil virus.",
        "Kaj reče ničla osmici? Lep pas imaš!",
        "Zakaj računalniku nikoli ni mraz? Ker ima vedno odprta okna.",
        "Moja tipkovnica in jaz sva si podobna. Oba najbolje delava, ko nekdo pritisne prave gumbe."
    };

    private static BrainDecision? TryFun(string q, string lang)
    {
        if (Regex.IsMatch(q, @"^(?:flip a coin|toss a coin|coin flip|heads or tails|vrzi kovanec|vrzi kovanček|vrzi kovancek|cifra ali grb|grb ali cifra|glava ali cifra)$"))
        {
            bool heads = Rng.Next(2) == 0;
            return Reply(Sl(lang) ? (heads ? "Grb." : "Cifra.") : (heads ? "Heads." : "Tails."), lang);
        }
        var dice = Regex.Match(SpokenNumbers.Replace(q), @"^(?:roll (?:a |the )?(?:die|dice)|roll (?<n>\d) dice|vrzi kocko|vrzi (?<n>\d) kock\w*)$");
        if (dice.Success)
        {
            int n = dice.Groups["n"].Success ? Math.Clamp(int.Parse(dice.Groups["n"].Value), 1, 6) : 1;
            var rolls = Enumerable.Range(0, n).Select(_ => Rng.Next(1, 7)).ToList();
            string list = string.Join(Sl(lang) ? " in " : " and ", rolls);
            return Reply(n == 1 ? (Sl(lang) ? $"Padla je {rolls[0]}." : $"You rolled a {rolls[0]}.")
                                : (Sl(lang) ? $"Padlo je {list}, skupaj {rolls.Sum()}." : $"You rolled {list}, {rolls.Sum()} in total."), lang);
        }
        var rnd = Regex.Match(SpokenNumbers.Replace(q), @"^(?:pick|choose|give me|say) a (?:random )?number (?:between|from) (?<a>-?\d+) (?:and|to) (?<b>-?\d+)$|^(?:izberi|daj mi|povej) (?:naključno |nakljucno |eno )?število (?:med|od) (?<a>-?\d+) (?:in|do) (?<b>-?\d+)$|^naključno število (?:med|od) (?<a>-?\d+) (?:in|do) (?<b>-?\d+)$");
        if (rnd.Success)
        {
            int a = int.Parse(rnd.Groups["a"].Value), b = int.Parse(rnd.Groups["b"].Value);
            if (a > b) (a, b) = (b, a);
            int v = Rng.Next(a, b + 1);
            return Reply($"{v}.", lang);
        }
        if (Regex.IsMatch(q, @"^(?:tell me a joke|say something funny|make me laugh|joke|tell a joke|another joke|povej (?:mi )?(?:šalo|salo|vic|nekaj smešnega|nekaj smesnega)|še en vic|se en vic|nasmej me)$"))
        {
            var pool = Sl(lang) ? JokesSl : JokesEn;
            return Reply(pool[Rng.Next(pool.Length)], lang);
        }
        return null;
    }

    private BrainDecision? TryBattery(string q, string lang)
    {
        if (!Regex.IsMatch(q, @"^(?:battery|battery level|battery status|how much battery(?: do i have| is left)?|what s my battery|whats my battery|what is my battery(?: level)?|how is my battery|baterija|stanje baterije|koliko (?:je )?baterije(?: imam| je še| je se| je ostalo)?|koliko imam baterije|koliko procentov baterije|koliko odstotkov (?:je )?baterije)$"))
            return null;
        var b = _battery();
        if (!b.Present)
            return Reply(Sl(lang) ? "Ta računalnik nima baterije." : "This PC doesn't have a battery.", lang);
        int pct = b.Percent;
        bool charging = b.PluggedIn;
        string extra = "";
        if (!charging && b.SecondsLeft > 0)
            extra = Sl(lang) ? $" Zdržala bo še približno {FormatDuration(TimeSpan.FromSeconds(b.SecondsLeft), lang)}." : $" About {FormatDuration(TimeSpan.FromSeconds(b.SecondsLeft), lang)} left.";
        return Reply(Sl(lang)
            ? $"Baterija je na {pct} odstotkih{(charging ? ", polni se" : "")}.{extra}"
            : $"Battery is at {pct}%{(charging ? " and charging" : "")}.{extra}", lang);
    }

    private static BrainDecision? TrySmallTalk(string q, string lang)
    {
        if (Regex.IsMatch(q, @"^(?:hi|hello|hey there|hello there|good morning|good afternoon|good evening|živjo|zivjo|zdravo|dober dan|dobro jutro|dober večer|dober vecer|hej|ojla|pozdravljen|pozdravljena)$"))
            return Reply(Sl(lang) ? "Živjo! Kako lahko pomagam?" : "Hi! What can I do for you?", lang);
        if (Regex.IsMatch(q, @"^(?:how are you|how are you doing|how s it going|hows it going|kako si|kako gre|kako ti gre|kako kaj)$"))
            return Reply(Sl(lang) ? "Odlično, hvala! Kar povej, kaj potrebuješ." : "I'm great, thanks! Just tell me what you need.", lang);
        if (Regex.IsMatch(q, @"^(?:thanks|thank you|thank you very much|thanks a lot|hvala|najlepša hvala|najlepsa hvala|hvala lepa|hvala ti|super hvala)$"))
            return Reply(Sl(lang) ? "Ni za kaj!" : "You're welcome!", lang);
        if (Regex.IsMatch(q, @"^(?:who are you|what are you|what s your name|whats your name|what is your name|kdo si|kdo si ti|kaj si|kako ti je ime|kako se imenuješ|kako se imenujes)$"))
            return Reply(Sl(lang) ? "Sem VoxPilot, tvoj glasovni pomočnik za ta računalnik." : "I'm VoxPilot, the voice assistant for this PC.", lang);
        if (Regex.IsMatch(q, @"^(?:what can you do|what can i say|what can i ask you|help|help me|what do you do|kaj znaš|kaj znas|kaj vse znaš|kaj vse znas|kaj lahko narediš|kaj lahko nardiš|kaj lahko naredis|pomoč|pomoc|pomagaj)$"))
        {
            return Reply(Sl(lang)
                ? "Lahko odpiram in zapiram aplikacije in zavihke, klikam povezave, tipkam, premikam miško, fotografiram, iščem po spletu. Povem ti uro, vreme, računam, pretvarjam enote, nastavim časovnik, budilko ali opomnik. Ukaze lahko tudi povežeš, na primer: odpri Chrome in potem poišči recepte."
                : "I can open and close apps and tabs, click links, type, move the mouse, take photos and search the web. I can tell you the time and weather, do maths, convert units, and set timers, alarms and reminders. You can chain commands too, like: open Chrome and then search for recipes.", lang);
        }
        return null;
    }
}

/// <summary>Turns spoken number words (English and Slovenian) into digits inside a normalized phrase.</summary>
public static class SpokenNumbers
{
    private static readonly Dictionary<string, int> Small = new()
    {
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7,
        ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14,
        ["fifteen"] = 15, ["sixteen"] = 16, ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19,
        ["nič"] = 0, ["nic"] = 0, ["ena"] = 1, ["eno"] = 1, ["en"] = 1, ["enega"] = 1, ["dva"] = 2, ["dve"] = 2,
        ["tri"] = 3, ["štiri"] = 4, ["stiri"] = 4, ["pet"] = 5, ["šest"] = 6, ["sest"] = 6, ["sedem"] = 7, ["osem"] = 8,
        ["devet"] = 9, ["deset"] = 10, ["enajst"] = 11, ["dvanajst"] = 12, ["trinajst"] = 13, ["štirinajst"] = 14,
        ["stirinajst"] = 14, ["petnajst"] = 15, ["šestnajst"] = 16, ["sestnajst"] = 16, ["sedemnajst"] = 17,
        ["osemnajst"] = 18, ["devetnajst"] = 19,
        // Slovenian clock locatives: "ob sedmih", "ob pol osmih"
        ["enih"] = 1, ["dveh"] = 2, ["treh"] = 3, ["štirih"] = 4, ["stirih"] = 4, ["petih"] = 5, ["šestih"] = 6,
        ["sestih"] = 6, ["sedmih"] = 7, ["osmih"] = 8, ["devetih"] = 9, ["desetih"] = 10, ["enajstih"] = 11,
        ["dvanajstih"] = 12,
    };

    private static readonly Dictionary<string, int> Tens = new()
    {
        ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fourty"] = 40, ["fifty"] = 50, ["sixty"] = 60,
        ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90,
        ["dvajset"] = 20, ["trideset"] = 30, ["štirideset"] = 40, ["stirideset"] = 40, ["petdeset"] = 50,
        ["šestdeset"] = 60, ["sestdeset"] = 60, ["sedemdeset"] = 70, ["osemdeset"] = 80, ["devetdeset"] = 90,
    };

    private static readonly Dictionary<string, int> Hundreds = new()
    {
        ["sto"] = 100, ["dvesto"] = 200, ["tristo"] = 300, ["štiristo"] = 400, ["stiristo"] = 400, ["petsto"] = 500,
        ["šeststo"] = 600, ["seststo"] = 600, ["sedemsto"] = 700, ["osemsto"] = 800, ["devetsto"] = 900,
    };

    private static readonly System.Text.RegularExpressions.Regex SlCompound = new(
        @"^(ena|en|dva|tri|štiri|stiri|pet|šest|sest|sedem|osem|devet)in(dvajset|trideset|štirideset|stirideset|petdeset|šestdeset|sestdeset|sedemdeset|osemdeset|devetdeset)$",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static int? Value(string w, out bool isMultiplier, out int multiplier)
    {
        isMultiplier = false; multiplier = 1;
        if (w is "hundred") { isMultiplier = true; multiplier = 100; return null; }
        if (w is "thousand" or "tisoč" or "tisoc") { isMultiplier = true; multiplier = 1000; return null; }
        if (Small.TryGetValue(w, out int v)) return v;
        if (Tens.TryGetValue(w, out v)) return v;
        if (Hundreds.TryGetValue(w, out v)) return v;
        var m = SlCompound.Match(w);
        if (m.Success)
        {
            int unit = Small.TryGetValue(m.Groups[1].Value == "en" ? "ena" : m.Groups[1].Value, out int u) ? u : 0;
            return Tens[m.Groups[2].Value] + unit;
        }
        return null;
    }

    public static string Replace(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text ?? "";
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var output = new List<string>();
        long total = 0, current = 0;
        bool inRun = false;

        void Flush()
        {
            if (inRun) output.Add((total + current).ToString(CultureInfo.InvariantCulture));
            total = 0; current = 0; inRun = false;
        }

        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i];
            int? v = Value(w, out bool isMul, out int mul);
            if (isMul)
            {
                if (!inRun && output.Count > 0 && long.TryParse(output[^1], out long prevDigits))
                {
                    output.RemoveAt(output.Count - 1);
                    inRun = true; current = prevDigits;
                }
                if (!inRun && (i > 0 && words[i - 1] is "a" or "an"))
                {
                    if (output.Count > 0 && output[^1] is "a" or "an") output.RemoveAt(output.Count - 1);
                    inRun = true; current = 1;
                }
                if (!inRun) { output.Add(w); continue; }
                if (mul == 100) current = (current == 0 ? 1 : current) * 100;
                else { total += (current == 0 ? 1 : current) * mul; current = 0; }
                continue;
            }
            if (v.HasValue)
            {
                // "twenty five" adds; "five twenty" would be two numbers ("7 30" style clock) → flush first.
                if (inRun && current % 100 != 0 && current % 10 == 0 && v.Value < 10) current += v.Value;
                else if (inRun && current % 100 == 0 && current > 0 && v.Value < 100) current += v.Value;
                else if (inRun && current == 0 && total > 0) current = v.Value;
                else { Flush(); inRun = true; current = v.Value; }
                continue;
            }
            // "one hundred and five" / "sto in pet": keep the run going through a connector.
            if (inRun && w is "and" or "in" && i + 1 < words.Length && Value(words[i + 1], out _, out _) is int nv && nv < 100 && (current % 100 == 0 && current > 0 || total > 0))
                continue;
            Flush();
            output.Add(w);
        }
        Flush();
        return string.Join(' ', output);
    }
}
