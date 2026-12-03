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

    private const string FinderRestartNote = "Der Neustart des Finders schließt seine Fenster, öffnet sie wieder und bricht laufende Kopiervorgänge ab.";

    private static IEnumerable<TweakDefinition> MacTweaks() =>
    [
        // ---- Finder ----
        Mac("mac.finder.show-all-extensions", TweakCategory.Finder, "Alle Dateiendungen anzeigen",
            "Der Finder zeigt bei jeder Datei die Endung an, auch „.app“ bei Programmen. So sieht man auf einen Blick, ob eine Datei ein Dokument " +
            "oder ein Programm ist.") with
        {
            Changes = [Flag(GlobalDomain, "AppleShowAllExtensions", true)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Recommended = true,
            Note = "Wirkt global, auch in Sichern- und Öffnen-Dialogen anderer Apps (dort nach deren Neustart). Dieselbe Einstellung wie Finder › " +
                   "Einstellungen › Erweitert › „Alle Dateinamensuffixe einblenden“. " + FinderRestartNote,
        },
        Mac("mac.finder.show-hidden-files", TweakCategory.Finder, "Versteckte Dateien anzeigen",
            "Der Finder zeigt auch versteckte Dateien und Ordner abgeblendet an, etwa .DS_Store-Dateien oder den Ordner „Library“ im Benutzerordner.") with
        {
            Changes = [Flag(Finder, "AppleShowAllFiles", true)],
            Effect = TweakEffect.FinderRestart,
            Risk = Risk.Caution,
            Note = "Versteckte Dateien werden überall sichtbar, auch auf dem Schreibtisch, und lassen sich versehentlich verschieben oder löschen " +
                   "(etwa .zshrc oder .ssh). ⌘⇧. im Finder schaltet die Anzeige ebenfalls um. " + FinderRestartNote,
        },
        Mac("mac.finder.show-path-bar", TweakCategory.Finder, "Pfadleiste anzeigen",
            "Unten im Finder-Fenster erscheint der Pfad des geöffneten Ordners. Jeder Ordner im Pfad lässt sich anklicken.") with
        {
            Changes = [Flag(Finder, "ShowPathbar", true)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Recommended = true,
            Note = "Dieselbe Einstellung wie Darstellung › „Pfadleiste einblenden“ (⌥⌘P) im Finder. " + FinderRestartNote,
        },
        Mac("mac.finder.show-status-bar", TweakCategory.Finder, "Statusleiste anzeigen",
            "Unten im Finder-Fenster stehen die Anzahl der Objekte und der freie Speicherplatz.") with
        {
            Changes = [Flag(Finder, "ShowStatusBar", true)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Recommended = true,
            Note = "Dieselbe Einstellung wie Darstellung › „Statusleiste einblenden“ (⌘/) im Finder. " + FinderRestartNote,
        },
        Mac("mac.finder.posix-path-in-title", TweakCategory.Finder, "Vollständigen Pfad im Fenstertitel zeigen",
            "Der Fenstertitel im Finder zeigt den ganzen Pfad, zum Beispiel /Users/anna/Documents, statt nur den Ordnernamen.") with
        {
            Changes = [Flag(Finder, "_FXShowPosixPathInTitle", true)],
            Effect = TweakEffect.FinderRestart,
            EffectUncertain = true,
            Note = "Ein privater Schlüssel: seit Big Sur wird der Titel oft gekürzt, für macOS 26 und 27 gibt es keinen Beleg. Der Benutzername steht " +
                   "dann auch in Bildschirmfotos und bei der Bildschirmfreigabe im Titel. " + FinderRestartNote,
        },
        Mac("mac.finder.folders-first", TweakCategory.Finder, "Ordner in Fenstern zuerst",
            "Beim Sortieren nach Name stehen Ordner in Finder-Fenstern oben, vor den Dateien.") with
        {
            Changes = [Flag(Finder, "_FXSortFoldersFirst", true)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Recommended = true,
            Note = "Dieselbe Einstellung wie Finder › Einstellungen › Erweitert › „Ordner oben anzeigen: Beim Sortieren nach Namen in Fenstern“. " +
                   FinderRestartNote,
        },
        Mac("mac.finder.folders-first-on-desktop", TweakCategory.Finder, "Ordner auf dem Schreibtisch zuerst",
            "Auf dem Schreibtisch stehen Ordner alphabetisch vor den Dateien.") with
        {
            Changes = [Flag(Finder, "_FXSortFoldersFirstOnDesktop", true)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Note = "Dieselbe Einstellung wie Finder › Einstellungen › Erweitert › „Ordner oben anzeigen: Auf dem Schreibtisch“. " + FinderRestartNote,
        },
        Mac("mac.finder.search-current-folder", TweakCategory.Finder, "Im aktuellen Ordner suchen",
            "Eine Suche im Finder-Fenster durchsucht zuerst den geöffneten Ordner statt den ganzen Mac.") with
        {
            Changes = [Preference(Finder, "FXDefaultSearchScope", PreferenceValue.String("SCcf"), PreferenceValue.String("SCev"))],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Recommended = true,
            Note = "Der Suchbereich lässt sich bei jeder Suche weiter umschalten. Dieselbe Einstellung wie Finder › Einstellungen › Erweitert › " +
                   "„Bei Suchvorgängen“. " + FinderRestartNote,
        },
        Mac("mac.finder.no-extension-change-warning", TweakCategory.Finder, "Keine Warnung beim Ändern der Endung",
            "Der Finder fragt nicht mehr nach, wenn man die Endung einer Datei umbenennt.") with
        {
            Changes = [Flag(Finder, "FXEnableExtensionChangeWarning", false)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.FinderRestart,
            Note = "Damit fällt eine Sicherheitsabfrage weg: Wer versehentlich .pdf in .txt umbenennt, bekommt keinen Hinweis mehr, und die Datei " +
                   "öffnet sich in der falschen App oder gar nicht. Zurückbenennen behebt das. Dieselbe Einstellung wie Finder › Einstellungen › " +
                   "Erweitert › „Vor dem Ändern einer Erweiterung warnen“. " + FinderRestartNote,
        },
        Mac("mac.finder.no-ds-store-network", TweakCategory.Finder, "Keine .DS_Store-Dateien auf Netzlaufwerken",
            "Der Finder liest und schreibt auf Netzwerkfreigaben keine versteckten .DS_Store-Dateien mehr. Ordner auf dem NAS öffnen sich schneller.") with
        {
            Changes = [Flag("com.apple.desktopservices", "DSDontWriteNetworkStores", true)],
            Effect = TweakEffect.SignOut,
            Recommended = true,
            Note = "Von Apple für SMB-Freigaben dokumentiert. Andere versteckte Dateien wie „._…“ können je nach Freigabe weiter entstehen. Auf " +
                   "Netzwerkfreigaben merkt sich der Finder dann keine Darstellung mehr (Symbolpositionen, Sortierung, Ansicht). Bestehende " +
                   ".DS_Store-Dateien bleiben liegen, der Tweak löscht nichts.",
        },

        // ---- Dock ----
        Mac("mac.dock.hide-recents", TweakCategory.Dock, "Zuletzt benutzte Apps nicht im Dock",
            "Das Dock zeigt keinen eigenen Bereich mit vorgeschlagenen und zuletzt benutzten Apps mehr. Es erscheinen nur noch angeheftete und " +
            "laufende Apps.") with
        {
            Changes = [Flag(Dock, "show-recents", false)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.DockRestart,
            Recommended = true,
            Note = "Dieselbe Einstellung wie Systemeinstellungen › Schreibtisch & Dock › „Vorgeschlagene und letzte Apps im Dock anzeigen“. Der " +
                   "Neustart lässt das Dock kurz verschwinden.",
        },
        Mac("mac.dock.autohide-fast", TweakCategory.Dock, "Dock ohne Verzögerung einblenden",
            "Ein automatisch ausgeblendetes Dock erscheint sofort, wenn der Mauszeiger an den Bildschirmrand kommt, und fährt schneller ein und aus.") with
        {
            Changes =
            [
                Preference(Dock, "autohide-delay", PreferenceValue.Float(0), PreferenceValue.Float(0.2)),
                Preference(Dock, "autohide-time-modifier", PreferenceValue.Float(0.25), PreferenceValue.Float(0.5)),
            ],
            Effect = TweakEffect.DockRestart,
            Note = "Wirkt nur bei Schreibtisch & Dock › „Dock automatisch ein- und ausblenden“. Ohne Verzögerung springt das Dock auch auf, wenn man " +
                   "nur kurz an den Rand kommt.",
        },
        Mac("mac.dock.minimize-scale", TweakCategory.Dock, "Schlichter Effekt beim Ablegen ins Dock",
            "Fenster schrumpfen beim Ablegen ins Dock (Minimieren) gleichmäßig, statt sich mit dem Trichter-Effekt hineinzuziehen. Das wirkt ruhiger " +
            "und etwas schneller.") with
        {
            Changes = [Preference(Dock, "mineffect", PreferenceValue.String("scale"), PreferenceValue.String("genie"))],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.DockRestart,
            Note = "Geschmackssache. Dieselbe Einstellung wie Systemeinstellungen › Schreibtisch & Dock › „Effekt beim Ablegen“.",
        },
        Mac("mac.dock.no-rearrange-spaces", TweakCategory.Dock, "Spaces nicht automatisch umordnen",
            "Die Schreibtische (Spaces) behalten ihre Reihenfolge, statt nach der letzten Nutzung umsortiert zu werden.") with
        {
            Changes = [Flag(Dock, "mru-spaces", false)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.DockRestart,
            Recommended = true,
            Note = "Bringt nur etwas, wenn mehrere Spaces genutzt werden. Dieselbe Einstellung wie Mission Control › „Spaces automatisch anhand der " +
                   "letzten Verwendung ausrichten“.",
        },

        // ---- Bildschirmfotos ----
        Mac("mac.screenshot.location-pictures", TweakCategory.Screenshots, "Bildschirmfotos im Ordner „Bilder“ sichern",
            "Neue Bildschirmfotos landen im Ordner „Bilder“ statt auf dem Schreibtisch. Der Schreibtisch bleibt aufgeräumt.") with
        {
            // the Desktop chosen in the Screenshot app is macOS' own place: standard, not a value of its own
            Changes = [new PreferenceChange { Place = ScreenCapture, Name = "location", AppliedHomeFolder = "Pictures", DefaultHomeFolder = "Desktop" }],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.MenuBarRestart,
            Recommended = true,
            Requires = new TweakCondition { HomeFolder = "Pictures", Reason = "Der Ordner „Bilder“ fehlt." },
            Note = "Die App „Bildschirmfoto“ (⇧⌘5 › Optionen › „Sichern unter“) schreibt dieselbe Einstellung – eine Wahl dort ersetzt den Tweak. Er " +
                   "wirkt nur, solange Bildschirmfotos als Datei gesichert werden, nicht in die Zwischenablage oder die Vorschau.",
        },
        Mac("mac.screenshot.no-shadow", TweakCategory.Screenshots, "Fensterfotos ohne Schatten",
            "Bildschirmfotos einzelner Fenster (⇧⌘4, dann Leertaste) haben keinen Schlagschatten und keinen transparenten Rand mehr.") with
        {
            Changes = [Flag(ScreenCapture, "disable-shadow", true)],
            Note = "Geschmackssache. Für ein einzelnes Foto genügt es, beim Klick auf das Fenster ⌥ gedrückt zu halten.",
        },
        Mac("mac.screenshot.no-thumbnail", TweakCategory.Screenshots, "Keine schwebende Vorschau nach Bildschirmfotos",
            "Nach einem Bildschirmfoto erscheint unten rechts keine Miniatur mehr. Die Datei wird sofort gesichert statt erst nach einigen Sekunden.") with
        {
            Changes = [Flag(ScreenCapture, "show-thumbnail", false)],
            VerifiedThrough = GoldenGate,
            Note = "Ohne Miniatur fehlt der schnelle Weg zu den Markierungen direkt nach der Aufnahme. Dieselbe Einstellung wie ⇧⌘5 › Optionen › " +
                   "„Schwebende Miniatur anzeigen“.",
        },
        Mac("mac.screenshot.format-jpg", TweakCategory.Screenshots, "Bildschirmfotos als JPG sichern",
            "Bildschirmfotos werden als JPG statt PNG gesichert. Die Dateien sind meist kleiner, verlieren aber etwas Qualität.") with
        {
            Changes = [Preference(ScreenCapture, "type", PreferenceValue.String("jpg"), PreferenceValue.String("png"))],
            Note = "Text und Bedienelemente wirken leicht unscharf, und JPG kennt keine Transparenz. Zurück geht es nur hier oder im Terminal – die App " +
                   "„Bildschirmfoto“ kann das Format nicht einstellen.",
        },

        // ---- Datenschutz ----
        Mac("mac.privacy.siri-dictation-sharing-off", TweakCategory.Privacy, "„Siri & Diktierfunktion verbessern“ aus",
            "Hast du „Siri & Diktierfunktion verbessern“ zugestimmt, speichert und prüft Apple künftig keine Audioaufnahmen der Siri- und " +
            "Diktier-Interaktionen von diesem Mac mehr. Ohne Zustimmung hält der Tweak die Ablehnung ausdrücklich fest. Siri selbst bleibt nutzbar.") with
        {
            // 2 = abgelehnt (what CIS and the STIG check), not set = never asked (Apple shares nothing without consent: the standard), 1 = agreed –
            // the person's own choice, never called "Standard"
            Changes = [Preference("com.apple.assistant.support", "Siri Data Sharing Opt-In Status", PreferenceValue.Int(2))],
            Effect = TweakEffect.SignOut,
            Recommended = true,
            BeforeVersion = GoldenGate,
            VerifiedThrough = Tahoe,
            Note = "Apple teilt Aufnahmen nur nach Zustimmung; ein „Eigener Wert“ heißt hier: zugestimmt. „Auf Standard zurücksetzen“ entfernt die " +
                   "Ablehnung wieder – macOS kann dann erneut fragen. Bereits bei Apple gespeicherte Aufnahmen werden nicht gelöscht – dafür in den " +
                   "Siri-Einstellungen den Verlauf löschen. Maßgeblich bleibt der Schalter unter Systemeinstellungen › Datenschutz & Sicherheit › " +
                   "Analyse & Verbesserungen.",
        },
        Mac("mac.privacy.save-local-not-icloud", TweakCategory.Privacy, "Neue Dokumente lokal statt in iCloud sichern",
            "Der Sichern-Dialog schlägt für neue Dokumente einen Ordner auf dem Mac vor statt iCloud Drive. So landen Dokumente nicht ungewollt in " +
            "der Cloud.") with
        {
            Changes = [Flag(GlobalDomain, "NSDocumentSaveNewDocumentsToCloud", false)],
            Effect = TweakEffect.SignOut,
            EffectUncertain = true,
            Requires = new TweakCondition { HomeFolder = "Library/Mobile Documents/com~apple~CloudDocs", Reason = "Ohne iCloud Drive wirkt das nicht." },
            Note = "Betrifft nur dokumentbasierte Apps (TextEdit, Pages, Numbers, Keynote, Vorschau). Ist in iCloud Drive „Ordner ‚Schreibtisch‘ & " +
                   "‚Dokumente‘“ an, landet auch der lokale Ordner „Dokumente“ in iCloud.",
        },

        // ---- System ----
        Mac("mac.system.expand-save-panel", TweakCategory.System, "Sichern-Dialog immer erweitert",
            "Der Sichern-Dialog öffnet sich gleich mit Seitenleiste und Ordneransicht statt in der kleinen Kurzform, sofern die App sich nichts " +
            "anderes gemerkt hat.") with
        {
            Changes =
            [
                Flag(GlobalDomain, "NSNavPanelExpandedStateForSaveMode", true),
                Flag(GlobalDomain, "NSNavPanelExpandedStateForSaveMode2", true),
            ],
            Effect = TweakEffect.SignOut,
            EffectUncertain = true,
            Note = "macOS merkt sich den Zustand inzwischen pro App: Hat eine App schon einen eigenen Wert, gilt dieser.",
        },
        Mac("mac.system.press-and-hold-off", TweakCategory.System, "Tastenwiederholung statt Akzentmenü",
            "Hält man eine Buchstabentaste gedrückt, wird das Zeichen wiederholt, statt das Menü mit Akzentbuchstaben (é, ñ …) einzublenden.") with
        {
            Changes = [Flag(GlobalDomain, "ApplePressAndHoldEnabled", false)],
            Effect = TweakEffect.SignOut,
            Note = "Die Umlaute der deutschen Tastatur sind nicht betroffen; Akzente gehen weiter über die Tottasten (´ rechts neben ß, ^ links neben 1). " +
                   "Das bequeme Akzentmenü fehlt dann.",
        },
        Mac("mac.system.click-wallpaper-no-desktop", TweakCategory.System, "Klick auf Hintergrundbild zeigt nicht den Schreibtisch",
            "Ein Klick auf das Hintergrundbild schiebt nicht mehr alle Fenster beiseite. Das entspricht der Einstellung „Schreibtisch einblenden: " +
            "Nur in Stage Manager“.") with
        {
            Changes = [Flag("com.apple.WindowManager", "EnableStandardClickToShowDesktop", false)],
            VerifiedThrough = GoldenGate,
            Effect = TweakEffect.SignOut,
            Recommended = true,
            MinVersion = Sonoma,
            Note = "Dieselbe Einstellung wie Systemeinstellungen › Schreibtisch & Dock › „Schreibtisch einblenden“. Wird oft sofort übernommen, sicher " +
                   "aber erst nach dem Abmelden.",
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
