namespace VoxPilot.Services;

public sealed record CommandExample(string Group, string English, string Slovenian, string Does);

/// <summary>The commands shown under "What you can say". Every phrase here is run by the tests.</summary>
public static class CommandCatalog
{
    private const string Apps = "Apps and tabs", Web = "Web and pages", Windows = "Windows", Mouse = "Clicking and mouse",
        Typing = "Typing and editing", Files = "Files and documents", Sound = "Sound and media", Ask = "Ask and remind", Control = "VoxPilot itself";

    public static readonly CommandExample[] All =
    [
        new(Apps, "Open Chrome", "Odpri Chrome", "Starts or opens any installed app"),
        new(Apps, "Close Chrome", "Zapri Chrome", "Closes that app"),
        new(Apps, "Open a new tab", "Odpri nov zavihek", "New browser tab"),
        new(Apps, "Close tab", "Zapri zavihek", "Closes the current tab"),
        new(Apps, "Next tab", "Naslednji zavihek", "Switches to the next tab"),

        new(Web, "Search for recipes", "Poišči recepte", "Searches the web"),
        new(Web, "Scroll down", "Pomakni dol", "Scrolls the page"),
        new(Web, "Go back", "Pojdi nazaj", "Previous page"),
        new(Web, "Click the first link", "Klikni na prvo povezavo", "Opens a link by its position"),
        new(Web, "Zoom in", "Približaj", "Makes the page larger"),

        new(Windows, "Snap left", "Pripni levo", "Half the screen on the left"),
        new(Windows, "Maximize", "Povečaj okno", "Fills the screen"),
        new(Windows, "Minimize", "Pomanjšaj okno", "Hides the window in the taskbar"),
        new(Windows, "Show desktop", "Pokaži namizje", "Clears the screen"),
        new(Windows, "Switch window", "Preklopi okno", "Goes to the previous window"),
        new(Windows, "Lock the computer", "Zakleni računalnik", "Locks Windows"),

        new(Mouse, "Show numbers", "Pokaži številke", "Numbers everything clickable. Then say a number."),
        new(Mouse, "Show grid", "Pokaži mrežo", "Nine zones for places without buttons"),
        new(Mouse, "Right click", "Desni klik", "Right mouse button where the pointer is"),
        new(Mouse, "Move the mouse up", "Premakni miško gor", "Nudges the pointer"),

        new(Typing, "Type hello world", "Napiši pozdravljen svet", "Types the text. In a text field you can simply talk."),
        new(Typing, "Scratch that", "Izbriši zadnje", "Takes back the last dictation"),
        new(Typing, "New line", "Nova vrstica", "Presses Enter"),
        new(Typing, "Copy", "Kopiraj", "Also paste, cut, undo, save and select all"),
        new(Typing, "Dictation mode", "Način narekovanja", "Types everything until you say “smart mode”"),

        new(Files, "Make a new folder called Designs", "Ustvari mapo Slike", "In the open File Explorer folder, or Documents"),
        new(Files, "Create a file notes.txt", "Ustvari datoteko zapiski.txt", "Creates and opens it"),
        new(Files, "Create a Google Doc", "Ustvari nov Google dokument", "Also Google Sheets and Slides"),
        new(Files, "Write an email about Friday's launch", "Napiši mail", "Opens a draft in Gmail"),
        new(Files, "Take a screenshot", "Naredi posnetek zaslona", "Saves it in Pictures\\VoxPilot"),

        new(Sound, "Volume up", "Povečaj glasnost", "Louder"),
        new(Sound, "Mute", "Utišaj zvok", "Sound off and on"),
        new(Sound, "Next song", "Naslednja pesem", "Skips the track"),

        new(Ask, "What time is it", "Koliko je ura", "Time and date"),
        new(Ask, "What's the weather", "Kakšno je vreme", "Asks Open-Meteo online"),
        new(Ask, "Set a timer for 5 minutes", "Nastavi časovnik za 5 minut", "Timers and alarms"),
        new(Ask, "Remind me to call Ana in 10 minutes", "Opomni me čez 10 minut naj pokličem Ano", "Reminders, kept after a restart"),
        new(Ask, "What is 15 percent of 80", "Koliko je 15 odstotkov od 80", "Calculates and converts units"),
        new(Ask, "How much battery do I have", "Koliko je baterije", "Charge and time left"),

        new(Control, "Hey Pilot", "Zbudi se", "Wakes VoxPilot. You can add the command right after it."),
        new(Control, "Go to sleep", "Pojdi spat", "Stops listening"),
    ];
}
