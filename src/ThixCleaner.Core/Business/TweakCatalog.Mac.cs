using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The macOS tweaks: keys of the person's own preferences (~/Library/Preferences), written with <c>defaults</c> – none needs administrator rights.
/// Checked against Apple's guides for macOS 15 and 27, Apple's support articles and macos-defaults.com; ThixCleaner reads every value back after
/// writing it. <c>VerifiedThrough</c> says how far a source reaches: macOS 27 only where Apple's guide for 27 documents the same switch (Finder,
/// Dock, Mission Control, the Screenshot app), macOS 15 for keys only the community documents – a newer macOS shows "nicht geprüft" for them.
/// Deliberately not here: everything that lowers security (LSQuarantine, Gatekeeper, SIP, firewall, FileVault, automatic updates, disk image checks,
/// the password after sleep), keys in /Library/Preferences (Time Machine), sandboxed apps (Safari, Mail, TextEdit), keys whose effect is not proven
/// (.DS_Store on USB drives, Apple's personalised ads) and settings that delete data by themselves.
/// </summary>
public static partial class TweakCatalog
{
    private const string GlobalDomain = "NSGlobalDomain";
    private const string Finder = "com.apple.finder";
    private const string Dock = "com.apple.dock";
    private const string ScreenCapture = "com.apple.screencapture";

    private static readonly Version Ventura = new(13, 0);
    private static readonly Version Sonoma = new(14, 0);
    private static readonly Version Sequoia = new(15, 0);
    private static readonly Version Tahoe = new(26, 0);
    private static readonly Version GoldenGate = new(27, 0);

    private static string FinderRestartNote => T("Der Neustart des Finders schließt seine Fenster, öffnet sie wieder und bricht laufende Kopiervorgänge ab.",
        "Restarting Finder closes its windows, opens them again and cancels copy operations in progress.");

    private static IEnumerable<TweakDefinition> MacTweaks() =>
    [
        // ---- Finder ----
        Mac("mac.finder.show-all-extensions", TweakCategory.Finder, T("Alle Dateiendungen anzeigen", "Show all file extensions"),
            T("Der Finder zeigt bei jeder Datei die Endung an, auch „.app“ bei Programmen. So sieht man auf einen Blick, ob eine Datei ein Dokument " +
              "oder ein Programm ist.",
              "Finder shows the extension of every file, including “.app” for programs. So you can see at a glance whether a file is a document " +
              "or a program.")) with
        {
            Changes = [Flag(GlobalDomain, "AppleShowAllExtensions", true)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Recommended = true,
            Note = T("Wirkt global, auch in Sichern- und Öffnen-Dialogen anderer Apps (dort nach deren Neustart). Dieselbe Einstellung wie Finder › " +
                     "Einstellungen › Erweitert › „Alle Dateinamensuffixe einblenden“. ",
                     "Applies everywhere, also in the save and open dialogs of other apps (there after they restart). The same setting as Finder › " +
                     "Settings › Advanced › “Show all filename extensions”. ") + FinderRestartNote,
        },
        Mac("mac.finder.show-hidden-files", TweakCategory.Finder, T("Versteckte Dateien anzeigen", "Show hidden files"),
            T("Der Finder zeigt auch versteckte Dateien und Ordner abgeblendet an, etwa .DS_Store-Dateien oder den Ordner „Library“ im Benutzerordner.",
              "Finder also shows hidden files and folders, dimmed, such as .DS_Store files or the folder “Library” in your home folder.")) with
        {
            Changes = [Flag(Finder, "AppleShowAllFiles", true)],
            Effect = TweakEffect.FinderRestart,
            Risk = Risk.Caution,
            Note = T("Versteckte Dateien werden überall sichtbar, auch auf dem Schreibtisch, und lassen sich versehentlich verschieben oder löschen " +
                     "(etwa .zshrc oder .ssh). ⌘⇧. im Finder schaltet die Anzeige ebenfalls um. ",
                     "Hidden files become visible everywhere, also on the desktop, and can be moved or deleted by accident (such as .zshrc or " +
                     ".ssh). ⌘⇧. in Finder also toggles them. ") + FinderRestartNote,
        },
        Mac("mac.finder.show-path-bar", TweakCategory.Finder, T("Pfadleiste anzeigen", "Show the path bar"),
            T("Unten im Finder-Fenster erscheint der Pfad des geöffneten Ordners. Jeder Ordner im Pfad lässt sich anklicken.",
              "The path of the open folder appears at the bottom of the Finder window. You can click any folder in the path.")) with
        {
            Changes = [Flag(Finder, "ShowPathbar", true)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Recommended = true,
            Note = T("Dieselbe Einstellung wie Darstellung › „Pfadleiste einblenden“ (⌥⌘P) im Finder. ",
                     "The same setting as View › “Show Path Bar” (⌥⌘P) in Finder. ") + FinderRestartNote,
        },
        Mac("mac.finder.show-status-bar", TweakCategory.Finder, T("Statusleiste anzeigen", "Show the status bar"),
            T("Unten im Finder-Fenster stehen die Anzahl der Objekte und der freie Speicherplatz.",
              "The bottom of the Finder window shows the number of items and the available space.")) with
        {
            Changes = [Flag(Finder, "ShowStatusBar", true)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Recommended = true,
            Note = T("Dieselbe Einstellung wie Darstellung › „Statusleiste einblenden“ (⌘/) im Finder. ",
                     "The same setting as View › “Show Status Bar” (⌘/) in Finder. ") + FinderRestartNote,
        },
        Mac("mac.finder.posix-path-in-title", TweakCategory.Finder, T("Vollständigen Pfad im Fenstertitel zeigen", "Show the full path in the window title"),
            T("Der Fenstertitel im Finder zeigt den ganzen Pfad, zum Beispiel /Users/anna/Documents, statt nur den Ordnernamen.",
              "The Finder window title shows the whole path, for example /Users/anna/Documents, instead of just the folder name.")) with
        {
            Changes = [Flag(Finder, "_FXShowPosixPathInTitle", true)],
            Effect = TweakEffect.FinderRestart,
            EffectUncertain = true,
            Note = T("Ein privater Schlüssel: seit Big Sur wird der Titel oft gekürzt, für macOS 26 und 27 gibt es keinen Beleg. Der Benutzername steht " +
                     "dann auch in Bildschirmfotos und bei der Bildschirmfreigabe im Titel. ",
                     "A private key: since Big Sur the title is often shortened, and there is no proof for macOS 26 and 27. Your user name then " +
                     "also shows in the title in screenshots and during screen sharing. ") + FinderRestartNote,
        },
        Mac("mac.finder.folders-first", TweakCategory.Finder, T("Ordner in Fenstern zuerst", "Folders first in windows"),
            T("Beim Sortieren nach Name stehen Ordner in Finder-Fenstern oben, vor den Dateien.",
              "When sorting by name, folders appear at the top of Finder windows, before the files.")) with
        {
            Changes = [Flag(Finder, "_FXSortFoldersFirst", true)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Recommended = true,
            Note = T("Dieselbe Einstellung wie Finder › Einstellungen › Erweitert › „Ordner oben anzeigen: Beim Sortieren nach Namen in Fenstern“. ",
                     "The same setting as Finder › Settings › Advanced › “Keep folders on top: In windows when sorting by name”. ") +
                   FinderRestartNote,
        },
        Mac("mac.finder.folders-first-on-desktop", TweakCategory.Finder, T("Ordner auf dem Schreibtisch zuerst", "Folders first on the desktop"),
            T("Auf dem Schreibtisch stehen Ordner alphabetisch vor den Dateien.",
              "On the desktop, folders appear in alphabetical order before the files.")) with
        {
            Changes = [Flag(Finder, "_FXSortFoldersFirstOnDesktop", true)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Note = T("Dieselbe Einstellung wie Finder › Einstellungen › Erweitert › „Ordner oben anzeigen: Auf dem Schreibtisch“. ",
                     "The same setting as Finder › Settings › Advanced › “Keep folders on top: On Desktop”. ") + FinderRestartNote,
        },
        Mac("mac.finder.search-current-folder", TweakCategory.Finder, T("Im aktuellen Ordner suchen", "Search the current folder"),
            T("Eine Suche im Finder-Fenster durchsucht zuerst den geöffneten Ordner statt den ganzen Mac.",
              "A search in the Finder window searches the open folder first instead of the whole Mac.")) with
        {
            Changes = [Preference(Finder, "FXDefaultSearchScope", PreferenceValue.String("SCcf"), PreferenceValue.String("SCev"))],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Recommended = true,
            Note = T("Der Suchbereich lässt sich bei jeder Suche weiter umschalten. Dieselbe Einstellung wie Finder › Einstellungen › Erweitert › " +
                     "„Bei Suchvorgängen“. ",
                     "You can still switch the search scope for each search. The same setting as Finder › Settings › Advanced › " +
                     "“When performing a search”. ") + FinderRestartNote,
        },
        Mac("mac.finder.no-extension-change-warning", TweakCategory.Finder, T("Keine Warnung beim Ändern der Endung", "No warning when changing an extension"),
            T("Der Finder fragt nicht mehr nach, wenn man die Endung einer Datei umbenennt.",
              "Finder no longer asks when you rename the extension of a file.")) with
        {
            Changes = [Flag(Finder, "FXEnableExtensionChangeWarning", false)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Note = T("Damit fällt eine Sicherheitsabfrage weg: Wer versehentlich .pdf in .txt umbenennt, bekommt keinen Hinweis mehr, und die Datei " +
                     "öffnet sich in der falschen App oder gar nicht. Zurückbenennen behebt das. Dieselbe Einstellung wie Finder › Einstellungen › " +
                     "Erweitert › „Vor dem Ändern einer Erweiterung warnen“. ",
                     "This removes a safety prompt: if you rename .pdf to .txt by accident, you get no notice anymore, and the file opens in the " +
                     "wrong app or not at all. Renaming it back fixes that. The same setting as Finder › Settings › Advanced › “Show warning " +
                     "before changing an extension”. ") + FinderRestartNote,
        },
        Mac("mac.finder.no-ds-store-network", TweakCategory.Finder, T("Keine .DS_Store-Dateien auf Netzlaufwerken", "No .DS_Store files on network drives"),
            T("Der Finder liest und schreibt auf Netzwerkfreigaben keine versteckten .DS_Store-Dateien mehr. Ordner auf dem NAS öffnen sich schneller.",
              "Finder no longer reads or writes hidden .DS_Store files on network shares. Folders on the NAS open faster.")) with
        {
            Changes = [Flag("com.apple.desktopservices", "DSDontWriteNetworkStores", true)],
            Effect = TweakEffect.SignOut,
            Recommended = true,
            Note = T("Von Apple für SMB-Freigaben dokumentiert. Andere versteckte Dateien wie „._…“ können je nach Freigabe weiter entstehen. Auf " +
                     "Netzwerkfreigaben merkt sich der Finder dann keine Darstellung mehr (Symbolpositionen, Sortierung, Ansicht). Bestehende " +
                     ".DS_Store-Dateien bleiben liegen, der Tweak löscht nichts.",
                     "Documented by Apple for SMB shares. Other hidden files such as “._…” can still appear, depending on the share. On network " +
                     "shares, Finder then no longer remembers how folders look (icon positions, sorting, view). Existing .DS_Store files stay; " +
                     "the tweak deletes nothing."),
        },

        // ---- Dock ----
        Mac("mac.dock.hide-recents", TweakCategory.Dock, T("Zuletzt benutzte Apps nicht im Dock", "No recent apps in the Dock"),
            T("Das Dock zeigt keinen eigenen Bereich mit vorgeschlagenen und zuletzt benutzten Apps mehr. Es erscheinen nur noch angeheftete und " +
              "laufende Apps.",
              "The Dock no longer shows a section of its own with suggested and recently used apps. Only pinned and running apps appear.")) with
        {
            Changes = [Flag(Dock, "show-recents", false)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.DockRestart,
            Recommended = true,
            Note = T("Dieselbe Einstellung wie Systemeinstellungen › Schreibtisch & Dock › „Vorgeschlagene und letzte Apps im Dock anzeigen“. Der " +
                     "Neustart lässt das Dock kurz verschwinden.",
                     "The same setting as System Settings › Desktop & Dock › “Show suggested and recent apps in Dock”. The restart makes the Dock " +
                     "disappear briefly."),
        },
        Mac("mac.dock.autohide-fast", TweakCategory.Dock, T("Dock ohne Verzögerung einblenden", "Show the Dock without delay"),
            T("Ein automatisch ausgeblendetes Dock erscheint sofort, wenn der Mauszeiger an den Bildschirmrand kommt, und fährt schneller ein und aus.",
              "A Dock that hides automatically appears at once when the pointer reaches the edge of the screen, and slides in and out faster.")) with
        {
            Changes =
            [
                Preference(Dock, "autohide-delay", PreferenceValue.Float(0), PreferenceValue.Float(0.2)),
                Preference(Dock, "autohide-time-modifier", PreferenceValue.Float(0.25), PreferenceValue.Float(0.5)),
            ],
            Effect = TweakEffect.DockRestart,
            Note = T("Wirkt nur bei Schreibtisch & Dock › „Dock automatisch ein- und ausblenden“. Ohne Verzögerung springt das Dock auch auf, wenn man " +
                     "nur kurz an den Rand kommt.",
                     "Only works with Desktop & Dock › “Automatically hide and show the Dock”. Without the delay, the Dock also pops up when you " +
                     "only touch the edge briefly."),
        },
        Mac("mac.dock.minimize-scale", TweakCategory.Dock, T("Schlichter Effekt beim Ablegen ins Dock", "Simple effect when minimizing to the Dock"),
            T("Fenster schrumpfen beim Ablegen ins Dock (Minimieren) gleichmäßig, statt sich mit dem Trichter-Effekt hineinzuziehen. Das wirkt ruhiger " +
              "und etwas schneller.",
              "Windows shrink evenly when you minimize them to the Dock, instead of being pulled in with the Genie effect. That feels calmer " +
              "and a little faster.")) with
        {
            Changes = [Preference(Dock, "mineffect", PreferenceValue.String("scale"), PreferenceValue.String("genie"))],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.DockRestart,
            Note = T("Geschmackssache. Dieselbe Einstellung wie Systemeinstellungen › Schreibtisch & Dock › „Effekt beim Ablegen“.",
                     "A matter of taste. The same setting as System Settings › Desktop & Dock › “Minimize windows using”."),
        },
        Mac("mac.dock.no-rearrange-spaces", TweakCategory.Dock, T("Spaces nicht automatisch umordnen", "Don’t rearrange Spaces automatically"),
            T("Die Schreibtische (Spaces) behalten ihre Reihenfolge, statt nach der letzten Nutzung umsortiert zu werden.",
              "The desktops (Spaces) keep their order instead of being re-sorted by most recent use.")) with
        {
            Changes = [Flag(Dock, "mru-spaces", false)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.DockRestart,
            Recommended = true,
            Note = T("Bringt nur etwas, wenn mehrere Spaces genutzt werden. Dieselbe Einstellung wie Mission Control › „Spaces automatisch anhand der " +
                     "letzten Verwendung ausrichten“.",
                     "Only helps if you use several Spaces. The same setting as Mission Control › “Automatically rearrange Spaces based on most " +
                     "recent use”."),
        },

        // ---- Bildschirmfotos ----
        Mac("mac.screenshot.location-pictures", TweakCategory.Screenshots, T("Bildschirmfotos im Ordner „Bilder“ sichern", "Save screenshots to the folder “Pictures”"),
            T("Neue Bildschirmfotos landen im Ordner „Bilder“ statt auf dem Schreibtisch. Der Schreibtisch bleibt aufgeräumt.",
              "New screenshots go into the folder “Pictures” instead of onto the desktop. The desktop stays tidy.")) with
        {
            // the Desktop chosen in the Screenshot app is macOS' own place: standard, not a value of its own
            Changes = [new PreferenceChange { Place = ScreenCapture, Name = "location", AppliedHomeFolder = "Pictures", DefaultHomeFolder = "Desktop" }],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.MenuBarRestart,
            Recommended = true,
            Requires = new TweakCondition { HomeFolder = "Pictures", Reason = T("Der Ordner „Bilder“ fehlt.", "The folder “Pictures” is missing.") },
            Note = T("Die App „Bildschirmfoto“ (⇧⌘5 › Optionen › „Sichern unter“) schreibt dieselbe Einstellung – eine Wahl dort ersetzt den Tweak. Er " +
                     "wirkt nur, solange Bildschirmfotos als Datei gesichert werden, nicht in die Zwischenablage oder die Vorschau.",
                     "The Screenshot app (⇧⌘5 › Options › “Save to”) writes the same setting – a choice there replaces the tweak. It only applies " +
                     "while screenshots are saved as a file, not to the clipboard or Preview."),
        },
        Mac("mac.screenshot.no-shadow", TweakCategory.Screenshots, T("Fensterfotos ohne Schatten", "Window screenshots without shadow"),
            T("Bildschirmfotos einzelner Fenster (⇧⌘4, dann Leertaste) haben keinen Schlagschatten und keinen transparenten Rand mehr.",
              "Screenshots of single windows (⇧⌘4, then Space bar) no longer have a drop shadow or a transparent border.")) with
        {
            Changes = [Flag(ScreenCapture, "disable-shadow", true)],
            Note = T("Geschmackssache. Für ein einzelnes Foto genügt es, beim Klick auf das Fenster ⌥ gedrückt zu halten.",
                     "A matter of taste. For a single screenshot, it is enough to hold ⌥ while you click the window."),
        },
        Mac("mac.screenshot.no-thumbnail", TweakCategory.Screenshots, T("Keine schwebende Vorschau nach Bildschirmfotos", "No floating thumbnail after screenshots"),
            T("Nach einem Bildschirmfoto erscheint unten rechts keine Miniatur mehr. Die Datei wird sofort gesichert statt erst nach einigen Sekunden.",
              "After a screenshot, no thumbnail appears at the bottom right anymore. The file is saved at once instead of after a few seconds.")) with
        {
            Changes = [Flag(ScreenCapture, "show-thumbnail", false)],
            VerifiedThrough = GoldenGate,
            Note = T("Ohne Miniatur fehlt der schnelle Weg zu den Markierungen direkt nach der Aufnahme. Dieselbe Einstellung wie ⇧⌘5 › Optionen › " +
                     "„Schwebende Miniatur anzeigen“.",
                     "Without the thumbnail, the quick way to Markup right after the capture is gone. The same setting as ⇧⌘5 › Options › " +
                     "“Show Floating Thumbnail”."),
        },
        Mac("mac.screenshot.format-jpg", TweakCategory.Screenshots, T("Bildschirmfotos als JPG sichern", "Save screenshots as JPG"),
            T("Bildschirmfotos werden als JPG statt PNG gesichert. Die Dateien sind meist kleiner, verlieren aber etwas Qualität.",
              "Screenshots are saved as JPG instead of PNG. The files are usually smaller but lose some quality.")) with
        {
            Changes = [Preference(ScreenCapture, "type", PreferenceValue.String("jpg"), PreferenceValue.String("png"))],
            Note = T("Text und Bedienelemente wirken leicht unscharf, und JPG kennt keine Transparenz. Zurück geht es nur hier oder im Terminal – die App " +
                     "„Bildschirmfoto“ kann das Format nicht einstellen.",
                     "Text and controls look slightly blurry, and JPG has no transparency. You can only switch back here or in Terminal – the " +
                     "Screenshot app cannot set the format."),
        },

        // ---- Datenschutz ----
        Mac("mac.privacy.siri-dictation-sharing-off", TweakCategory.Privacy, T("„Siri & Diktierfunktion verbessern“ aus", "Turn off “Improve Siri & Dictation”"),
            T("Hast du „Siri & Diktierfunktion verbessern“ zugestimmt, speichert und prüft Apple künftig keine Audioaufnahmen der Siri- und " +
              "Diktier-Interaktionen von diesem Mac mehr. Ohne Zustimmung hält der Tweak die Ablehnung ausdrücklich fest. Siri selbst bleibt nutzbar.",
              "If you agreed to “Improve Siri & Dictation”, Apple will no longer store and review audio recordings of Siri and Dictation " +
              "interactions from this Mac. Without consent, the tweak records the refusal explicitly. Siri itself stays usable.")) with
        {
            // 2 = abgelehnt (what CIS and the STIG check), not set = never asked (Apple shares nothing without consent: the standard), 1 = agreed –
            // the person's own choice, never called "Standard"
            Changes = [Preference("com.apple.assistant.support", "Siri Data Sharing Opt-In Status", PreferenceValue.Int(2))],
            Effect = TweakEffect.SignOut,
            Recommended = true,
            BeforeVersion = GoldenGate,
            VerifiedThrough = Tahoe,
            Note = T("Apple teilt Aufnahmen nur nach Zustimmung; ein „Eigener Wert“ heißt hier: zugestimmt. „Auf Standard zurücksetzen“ entfernt die " +
                     "Ablehnung wieder – macOS kann dann erneut fragen. Bereits bei Apple gespeicherte Aufnahmen werden nicht gelöscht – dafür in den " +
                     "Siri-Einstellungen den Verlauf löschen. Maßgeblich bleibt der Schalter unter Systemeinstellungen › Datenschutz & Sicherheit › " +
                     "Analyse & Verbesserungen.",
                     "Apple shares recordings only with consent; a “Custom value” here means: agreed. “Reset to default” removes the refusal " +
                     "again – macOS may then ask again. Recordings already stored at Apple are not deleted – to do that, delete the history in the " +
                     "Siri settings. What counts is still the switch under System Settings › Privacy & Security › Analytics & Improvements."),
        },
        Mac("mac.privacy.save-local-not-icloud", TweakCategory.Privacy, T("Neue Dokumente lokal statt in iCloud sichern", "Save new documents locally instead of in iCloud"),
            T("Der Sichern-Dialog schlägt für neue Dokumente einen Ordner auf dem Mac vor statt iCloud Drive. So landen Dokumente nicht ungewollt in " +
              "der Cloud.",
              "The save dialog suggests a folder on the Mac for new documents instead of iCloud Drive. So documents don’t end up in the cloud " +
              "by accident.")) with
        {
            Changes = [Flag(GlobalDomain, "NSDocumentSaveNewDocumentsToCloud", false)],
            Effect = TweakEffect.SignOut,
            EffectUncertain = true,
            Requires = new TweakCondition
            {
                HomeFolder = "Library/Mobile Documents/com~apple~CloudDocs",
                Reason = T("Ohne iCloud Drive wirkt das nicht.", "This has no effect without iCloud Drive."),
            },
            Note = T("Betrifft nur dokumentbasierte Apps (TextEdit, Pages, Numbers, Keynote, Vorschau). Ist in iCloud Drive „Ordner ‚Schreibtisch‘ & " +
                     "‚Dokumente‘“ an, landet auch der lokale Ordner „Dokumente“ in iCloud.",
                     "Only affects document-based apps (TextEdit, Pages, Numbers, Keynote, Preview). If “Desktop & Documents Folders” is on in " +
                     "iCloud Drive, the local folder “Documents” ends up in iCloud too."),
        },

        // ---- System ----
        Mac("mac.system.expand-save-panel", TweakCategory.System, T("Sichern-Dialog immer erweitert", "Always expand the save dialog"),
            T("Der Sichern-Dialog öffnet sich gleich mit Seitenleiste und Ordneransicht statt in der kleinen Kurzform, sofern die App sich nichts " +
              "anderes gemerkt hat.",
              "The save dialog opens right away with the sidebar and the folder view instead of the small short form, unless the app has " +
              "remembered otherwise.")) with
        {
            Changes =
            [
                Flag(GlobalDomain, "NSNavPanelExpandedStateForSaveMode", true),
                Flag(GlobalDomain, "NSNavPanelExpandedStateForSaveMode2", true),
            ],
            Effect = TweakEffect.SignOut,
            EffectUncertain = true,
            Note = T("macOS merkt sich den Zustand inzwischen pro App: Hat eine App schon einen eigenen Wert, gilt dieser.",
                     "macOS now remembers the state per app: if an app already has a value of its own, that one applies."),
        },
        Mac("mac.system.press-and-hold-off", TweakCategory.System, T("Tastenwiederholung statt Akzentmenü", "Key repeat instead of the accent menu"),
            T("Hält man eine Buchstabentaste gedrückt, wird das Zeichen wiederholt, statt das Menü mit Akzentbuchstaben (é, ñ …) einzublenden.",
              "Holding down a letter key repeats the character instead of showing the menu with accented letters (é, ñ …).")) with
        {
            Changes = [Flag(GlobalDomain, "ApplePressAndHoldEnabled", false)],
            Effect = TweakEffect.SignOut,
            Note = T("Die Umlaute der deutschen Tastatur sind nicht betroffen; Akzente gehen weiter über die Tottasten (´ rechts neben ß, ^ links neben 1). " +
                     "Das bequeme Akzentmenü fehlt dann.",
                     "Keys of their own, such as the umlauts of a German keyboard, are not affected; accents still work through dead keys (on a US " +
                     "keyboard, for example ⌥E, then e for é). The convenient accent menu is gone then."),
        },
        Mac("mac.system.click-wallpaper-no-desktop", TweakCategory.System,
            T("Klick auf Hintergrundbild zeigt nicht den Schreibtisch", "Clicking the wallpaper doesn’t show the desktop"),
            T("Ein Klick auf das Hintergrundbild schiebt nicht mehr alle Fenster beiseite. Das entspricht der Einstellung „Schreibtisch einblenden: " +
              "Nur in Stage Manager“.",
              "A click on the wallpaper no longer moves all windows aside. That matches the setting “Click wallpaper to reveal desktop: Only " +
              "in Stage Manager”.")) with
        {
            Changes = [Flag("com.apple.WindowManager", "EnableStandardClickToShowDesktop", false)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.SignOut,
            Recommended = true,
            MinVersion = Sonoma,
            Note = T("Dieselbe Einstellung wie Systemeinstellungen › Schreibtisch & Dock › „Schreibtisch einblenden“. Wird oft sofort übernommen, sicher " +
                     "aber erst nach dem Abmelden.",
                     "The same setting as System Settings › Desktop & Dock › “Click wallpaper to reveal desktop”. Often applied at once, but " +
                     "reliably only after signing out."),
        },
    ];

    private static TweakDefinition Mac(string id, TweakCategory category, string name, string description) => new()
    {
        Id = id,
        Category = category,
        Name = name,
        Description = description,
        Platform = OsPlatform.MacOS,
        Effect = TweakEffect.Immediately,
        MinVersion = Ventura,
        // a key only the community documents (macos-defaults.com): checked through macOS 15 – the tweaks Apple's guide for 27 documents say so
        VerifiedThrough = Sequoia,
    };
}
