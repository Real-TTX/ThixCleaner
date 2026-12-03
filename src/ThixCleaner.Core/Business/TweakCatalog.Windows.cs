using ThixCleaner.Core.Machines;
using ThixCleaner.Core.Models;

namespace ThixCleaner.Core.Business;

/// <summary>
/// The Windows tweaks (vetted against Microsoft's documentation and a Windows 11 25H2 computer, read only). Every change is HKCU, so no tweak needs
/// administrator rights today. Deliberately not here, because SafetyGuard never lets a feature write a Policies key or HKU: "Websuche im
/// Startmenü aus" (DisableSearchBoxSuggestions in HKCU\Software\Policies), "Nur erforderliche Diagnosedaten" (AllowTelemetry) and
/// "Aktivitätsverlauf nicht speichern" (PublishUserActivities / UploadUserActivities, both in HKLM\SOFTWARE\Policies). Also not here: what UCPD
/// protects (TaskbarDa, the Search and SearchSettings keys, the feeds), what lowers security (Defender, SmartScreen, UAC, firewall, updates),
/// services, and what only works as a policy of Enterprise / Education.
/// </summary>
public static partial class TweakCatalog
{
    private const string CurrentVersion = @"HKCU\Software\Microsoft\Windows\CurrentVersion";
    private const string Advanced = CurrentVersion + @"\Explorer\Advanced";
    private const string ContentDelivery = CurrentVersion + @"\ContentDeliveryManager";
    private const string UserClasses = @"HKCU\Software\Classes\CLSID";
    private const string MachineClasses = @"HKLM\SOFTWARE\Classes\CLSID";

    private static readonly Version Windows10Version1607 = new(10, 0, 14393);
    private static readonly Version Windows10Version1703 = new(10, 0, 15063);
    private static readonly Version Windows10Version1803 = new(10, 0, 17134);
    private static readonly Version Windows10Version20H2 = new(10, 0, 19042);
    private static readonly Version Windows11 = new(10, 0, 22000);
    private static readonly Version Windows11Version22H2 = new(10, 0, 22621);
    private static readonly Version Windows11EndTask = new(10, 0, 22631, 2715);
    private static readonly Version Windows11Version24H2 = new(10, 0, 26100);

    private static IEnumerable<TweakDefinition> WindowsTweaks() =>
    [
        // ---- Datenschutz ----
        Windows("win.privacy.advertising-id", TweakCategory.Privacy, "Werbe-ID ausschalten",
            "Apps können deine Werbe-ID nicht mehr für personalisierte Werbung verwenden. Die Menge der Werbung bleibt gleich; Apps können sie nur " +
            "nicht mehr über die Werbe-ID auf dich zuschneiden.") with
        {
            Changes =
            [
                DWord(CurrentVersion + @"\AdvertisingInfo", "Enabled", 0, 1, absentIsStandard: true),
                // Windows 11 24H2 and newer keep the state also in CPSS: written only where that key already is, never made
                DWord(CurrentVersion + @"\CPSS\Store\AdvertisingInfo", "Value", 0, 1, absentIsStandard: true,
                    when: KeyExists(CurrentVersion + @"\CPSS\Store\AdvertisingInfo")),
            ],
            Recommended = true,
            MinVersion = Windows10Version1607,
            Policies = [new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy")],
            Note = "Andere personalisierte Werbung, etwa über Cookies von Websites, betrifft das nicht. Auf Windows 11 24H2 und neuer hält Windows den " +
                   "Zustand zusätzlich im undokumentierten CPSS-Speicher – ThixCleaner ändert ihn dort mit, wenn es ihn gibt, damit die Einstellungen " +
                   "den Zustand stimmig anzeigen.",
        },
        Windows("win.privacy.tailored-experiences", TweakCategory.Privacy, "Personalisierte Angebote aus",
            "Windows nutzt Informationen über dein Gerät und seine Nutzung nicht mehr für persönlich zugeschnittene Tipps, Werbung und Empfehlungen.") with
        {
            // 2 is what Windows writes itself while diagnostic data is "required" only (the feature is off): its own value, standard – never set back to 1
            Changes = [DWord(CurrentVersion + @"\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1, absentIsStandard: true, alsoStandard: 2)],
            Recommended = true,
            MinVersion = Windows10Version1703,
            Policies = [new(@"HKCU\Software\Policies\Microsoft\Windows\CloudContent", "DisableTailoredExperiencesWithDiagnosticData")],
            Note = "In neueren Versionen heißt die Einstellung „Personalisierte Angebote“ (Datenschutz und Sicherheit), früher „Maßgeschneiderte " +
                   "Benutzererfahrungen“. Werbung verschwindet nicht, sie wird nur weniger persönlich.",
        },
        Windows("win.privacy.language-list", TweakCategory.Privacy, "Sprachliste nicht an Websites geben",
            "Windows gibt Websites deine Liste bevorzugter Sprachen nicht mehr preis. Browser mit eigener Spracheinstellung – Chrome, Firefox, Edge – " +
            "senden ihre Sprachen weiter.") with
        {
            Changes = [DWord(@"HKCU\Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 1, null, alsoStandard: 0)],
            // Microsoft documents the switch, not which programs honour it – today's browsers keep a language list of their own: not recommended
            Effect = TweakEffect.SignOut,
            EffectUncertain = true,
            Note = "Dieselbe Einstellung wie Datenschutz und Sicherheit › Allgemein › „Websites den Zugriff auf meine Sprachliste gestatten …“. " +
                   "Welche Programme den Wert beachten, beschreibt Microsoft nicht; die Spracheinstellungen der Browser bleiben unberührt.",
        },
        Windows("win.privacy.app-launch-tracking", TweakCategory.Privacy, "App-Starts nicht verfolgen",
            "Windows merkt sich nicht mehr, welche Apps du startest, um Start und Suche danach zu sortieren.") with
        {
            Changes = [DWord(Advanced, "Start_TrackProgs", 0, null, alsoStandard: 1)],
            Effect = TweakEffect.ExplorerRestart,
            Note = "Die Liste „Meistverwendet“ im Start verschwindet, und Suchergebnisse werden nicht mehr nach Nutzung sortiert. Microsoft beschreibt " +
                   "die Funktion als Sortierhilfe auf dem Gerät, nicht als Datenübertragung – deshalb nicht empfohlen.",
        },
        Windows("win.privacy.settings-suggestions", TweakCategory.Privacy, "Vorschläge in den Einstellungen aus",
            "Die Einstellungen-App zeigt keine vorgeschlagenen Inhalte und App-Empfehlungen mehr.") with
        {
            Changes =
            [
                DWord(ContentDelivery, "SubscribedContent-338393Enabled", 0, null, alsoStandard: 1),
                DWord(ContentDelivery, "SubscribedContent-353694Enabled", 0, null, alsoStandard: 1),
                DWord(ContentDelivery, "SubscribedContent-353696Enabled", 0, null, alsoStandard: 1),
            ],
            Recommended = true,
            MinVersion = Windows10Version1803,
            Note = "Diese Werte sind nur von der Community dokumentiert. Feature-Updates setzen sie gelegentlich zurück – nach einem Update zeigt die " +
                   "Seite dann wieder „Standard“.",
        },
        Windows("win.privacy.feedback-frequency", TweakCategory.Privacy, "Nie nach Feedback fragen",
            "Windows fragt dich nicht mehr in Benachrichtigungen nach deiner Meinung.") with
        {
            Changes =
            [
                DWord(@"HKCU\Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0, null),
                // Microsoft's table: "Nie" is 0 / 0 (the Settings app removes the period instead – both count as applied), "Automatisch" removes both;
                // a period of its own (einmal am Tag, pro Woche, immer) goes with "Anwenden" and "Standard" (its value is in the journal)
                new RegistryChange
                {
                    Place = @"HKCU\Software\Microsoft\Siuf\Rules",
                    Name = "PeriodInNanoSeconds",
                    AlsoApplied = [RegistryValue.QWord("PeriodInNanoSeconds", 0), RegistryValue.DWord("PeriodInNanoSeconds", 0)],
                },
            ],
            Recommended = true,
            Policies = [new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "DoNotShowFeedbackNotifications")],
            Note = "In Insider-Builds lässt Windows das nicht ändern. Der Feedback-Hub selbst bleibt unberührt. „Auf Standard zurücksetzen“ stellt " +
                   "„Automatisch“ wieder her.",
        },
        Windows("win.privacy.inking-typing", TweakCategory.Privacy, "Freihand- und Eingabe-Personalisierung aus",
            "Windows lernt nicht mehr aus deiner Handschrift und deinen Eingaben und sendet keine Eingabedaten zur Verbesserung an Microsoft.") with
        {
            Changes =
            [
                DWord(@"HKCU\Software\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 1, 0, absentIsStandard: true),
                DWord(@"HKCU\Software\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 1, 0, absentIsStandard: true),
                DWord(@"HKCU\Software\Microsoft\InputPersonalization\TrainedDataStore", "HarvestContacts", 0, 1, absentIsStandard: true),
                DWord(@"HKCU\Software\Microsoft\Personalization\Settings", "AcceptedPrivacyPolicy", 0, 1, absentIsStandard: true),
                DWord(CurrentVersion + @"\CPSS\Store\InkingAndTypingPersonalization", "Value", 0, 1, absentIsStandard: true,
                    when: KeyExists(CurrentVersion + @"\CPSS\Store\InkingAndTypingPersonalization")),
                DWord(@"HKCU\Software\Microsoft\Input\TIPC", "Enabled", 0, null, alsoStandard: 1),
            ],
            Effect = TweakEffect.SignOut,
            Policies =
            [
                new(@"HKLM\SOFTWARE\Policies\Microsoft\InputPersonalization", "AllowInputPersonalization"),
                new(@"HKLM\SOFTWARE\Policies\Microsoft\InputPersonalization", "RestrictImplicitInkCollection"),
                new(@"HKLM\SOFTWARE\Policies\Microsoft\InputPersonalization", "RestrictImplicitTextCollection"),
                // "Improve inking and typing recognition" (TextInput/AllowLinguisticDataCollection) decides the switch of TIPC
                new(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\TextInput", "AllowLinguisticDataCollection"),
            ],
            Note = "Wer den Schalter in den Einstellungen ausschaltet, verliert laut Microsoft die gelernte Wortliste – ob das auch bei dieser Änderung " +
                   "passiert, ist nicht belegt. Zurücksetzen stellt nur die Einstellung wieder her, nicht die Wortliste. Wortvorschläge werden weniger " +
                   "persönlich.",
        },
        Windows("win.privacy.online-speech", TweakCategory.Privacy, "Online-Spracherkennung aus",
            "Spracheingaben werden nicht mehr an Microsofts Cloud-Spracherkennung gesendet.") with
        {
            Changes = [DWord(@"HKCU\Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", 0, null, alsoStandard: 1)],
            Policies = [new(@"HKLM\SOFTWARE\Policies\Microsoft\InputPersonalization", "AllowInputPersonalization")],
            Note = "Laut Microsoft nutzt das Diktieren (Windows-Taste + H) die Online-Spracherkennung und funktioniert danach nicht mehr. Funktionen, " +
                   "die nur auf dem Gerät laufen – etwa die Sprachausgabe –, bleiben.",
        },

        // ---- Startmenü ----
        Windows("win.start.recommendations", TweakCategory.Start, "Empfehlungen im Start ausblenden",
            "Das Startmenü zeigt keine Tipps, App-Werbung und Kontohinweise mehr.") with
        {
            Changes =
            [
                DWord(Advanced, "Start_IrisRecommendations", 0, null, alsoStandard: 1, when: From(Windows11Version22H2)),
                DWord(Advanced, "Start_AccountNotifications", 0, null, alsoStandard: 1, when: From(Windows11Version22H2)),
                DWord(ContentDelivery, "SubscribedContent-338388Enabled", 0, null, alsoStandard: 1, when: Before(Windows11)),
                DWord(ContentDelivery, "SystemPaneSuggestionsEnabled", 0, 1, absentIsStandard: true, when: Before(Windows11)),
            ],
            Effect = TweakEffect.ExplorerRestart,
            Recommended = true,
            Note = "Der Bereich „Empfohlen“ mit zuletzt geöffneten Dateien bleibt sichtbar. Feature-Updates setzen diese Werte gelegentlich zurück.",
        },
        Windows("win.start.silent-app-installs", TweakCategory.Start, "Vorgeschlagene Apps nicht installieren",
            "Windows installiert beworbene Apps nicht mehr still im Hintergrund.") with
        {
            Changes = [DWord(ContentDelivery, "SilentInstalledAppsEnabled", 0, 1, absentIsStandard: true)],
            Recommended = true,
            Note = "Bereits installierte Werbe-Apps bleiben – Apps zu entfernen gehört bewusst nicht zu den Tweaks. Feature-Updates können den Wert " +
                   "zurücksetzen.",
        },

        // ---- Tipps & Werbung ----
        Windows("win.tips.windows-tips", TweakCategory.Tips, "Tipps bei der Nutzung aus",
            "Windows zeigt keine Benachrichtigungen mit Tipps, Tricks und Vorschlägen mehr.") with
        {
            Changes = [DWord(ContentDelivery, "SubscribedContent-338389Enabled", 0, 1, absentIsStandard: true)],
            Recommended = true,
            Note = "Das ist der Wert hinter dem Schalter „Tipps und Vorschläge“ der Einstellungen. Feature-Updates können ihn zurücksetzen.",
        },
        Windows("win.tips.setup-nags", TweakCategory.Tips, "Einrichtungs-Hinweise nach Updates aus",
            "Nach Updates erscheinen keine Willkommensseiten und kein „Holen Sie noch mehr aus Windows heraus“ mehr.") with
        {
            Changes =
            [
                DWord(ContentDelivery, "SubscribedContent-310093Enabled", 0, null, alsoStandard: 1),
                DWord(CurrentVersion + @"\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, null, alsoStandard: 1),
            ],
            Recommended = true,
            MinVersion = Windows10Version20H2,
            Note = "Wirkt ab dem nächsten Update bzw. der nächsten Anmeldung. Einzelne Microsoft-365-Erinnerungen kommen über andere Wege und können " +
                   "trotzdem erscheinen.",
        },
        Windows("win.tips.lock-screen", TweakCategory.Tips, "Tipps auf dem Sperrbildschirm aus",
            "Der Sperrbildschirm zeigt keine Wissenswertes-, Tipp- und Werbetexte mehr.") with
        {
            Changes =
            [
                DWord(ContentDelivery, "RotatingLockScreenOverlayEnabled", 0, 1, absentIsStandard: true),
                DWord(ContentDelivery, "SubscribedContent-338387Enabled", 0, null, alsoStandard: 1),
            ],
            Recommended = true,
            Note = "Wirkt nur, wenn als Sperrbildschirm „Bild“ oder „Diashow“ eingestellt ist – mit „Windows-Blickpunkt“ zeigt Windows seine Texte " +
                   "weiter an.",
        },

        // ---- Explorer ----
        Windows("win.explorer.file-extensions", TweakCategory.Explorer, "Dateiendungen anzeigen",
            "Der Explorer zeigt Endungen wie .pdf oder .exe immer an. So erkennst du getarnte Dateien leichter.") with
        {
            Changes = [DWord(Advanced, "HideFileExt", 0, 1, absentIsStandard: true)],
            Effect = TweakEffect.ExplorerRestart,
            Recommended = true,
            Note = "Neue Explorer-Fenster übernehmen die Einstellung oft sofort, offene erst nach einem Neustart des Explorers.",
        },
        Windows("win.explorer.hidden-files", TweakCategory.Explorer, "Versteckte Dateien anzeigen",
            "Der Explorer zeigt auch versteckte Dateien und Ordner an, zum Beispiel AppData. Geschützte Systemdateien bleiben verborgen.") with
        {
            Changes = [DWord(Advanced, "Hidden", 1, 2, absentIsStandard: true)],
            Effect = TweakEffect.ExplorerRestart,
            Note = "Mehr Einträge in Ordnern und auf dem Desktop. Versteckte Dateien sind oft Konfigurationsdaten – vor dem Löschen prüfen.",
        },
        Windows("win.explorer.open-this-pc", TweakCategory.Explorer, "Explorer öffnet „Dieser PC“",
            "Ein neues Explorer-Fenster startet mit „Dieser PC“ statt mit „Start“ bzw. dem Schnellzugriff.") with
        {
            Changes = [DWord(Advanced, "LaunchTo", 1, null, alsoStandard: 2)],
            Note = "Wirkt für neue Explorer-Fenster, spätestens nach einem Neustart des Explorers. Passt zu „‚Start‘ im Explorer ausblenden“.",
        },
        Windows("win.explorer.compact-view", TweakCategory.Explorer, "Kompakte Ansicht im Explorer",
            "Der Explorer zeigt Listen mit weniger Abstand, so passen mehr Einträge auf den Bildschirm.") with
        {
            Changes = [DWord(Advanced, "UseCompactMode", 1, null, alsoStandard: 0)],
            Effect = TweakEffect.ExplorerRestart,
            MinVersion = Windows11,
            Note = "Auf Touch-Geräten sind die Einträge schwerer zu treffen.",
        },
        Windows("win.explorer.full-path", TweakCategory.Explorer, "Vollständigen Pfad im Titel zeigen",
            "Der Explorer zeigt im Fenster- bzw. Tab-Titel den vollständigen Ordnerpfad.") with
        {
            Changes = [DWord(CurrentVersion + @"\Explorer\CabinetState", "FullPath", 1, 0, absentIsStandard: true)],
            Effect = TweakEffect.ExplorerRestart,
            Note = "Unter Windows 11 mit Tabs erscheint der Pfad im Tab- bzw. Taskleistentitel; eine klassische Titelleiste gibt es dort nicht mehr.",
        },
        Windows("win.explorer.hide-gallery", TweakCategory.Explorer, "„Galerie“ im Explorer ausblenden",
            "Der Eintrag „Galerie“ verschwindet aus dem Navigationsbereich des Explorers.") with
        {
            Changes =
            [
                KeyWith(UserClasses + @"\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}", RegistryValue.DWord("System.IsPinnedToNameSpaceTree", 0),
                    UserClasses + @"\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}"),
            ],
            Effect = TweakEffect.ExplorerRestart,
            MinVersion = Windows11Version22H2,
            Requires = KeyExists(MachineClasses + @"\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}", "Die „Galerie“ gibt es auf diesem Windows nicht."),
            Note = "Kumulative Updates bringen die Galerie manchmal zurück. Der Eintrag für alle Benutzer (HKLM) bleibt unberührt.",
        },
        Windows("win.explorer.hide-home", TweakCategory.Explorer, "„Start“ im Explorer ausblenden",
            "Der Eintrag „Start“ (Home) verschwindet aus dem Navigationsbereich des Explorers.") with
        {
            Changes =
            [
                KeyWith(UserClasses + @"\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}", RegistryValue.DWord("System.IsPinnedToNameSpaceTree", 0),
                    UserClasses + @"\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}"),
            ],
            Effect = TweakEffect.ExplorerRestart,
            MinVersion = Windows11Version22H2,
            Requires = KeyExists(MachineClasses + @"\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}", "„Start“ gibt es im Explorer dieses Windows nicht."),
            Note = "Ohne „Explorer öffnet ‚Dieser PC‘“ startet der Explorer weiter auf der ausgeblendeten Startseite – am besten beides zusammen " +
                   "anwenden. Kumulative Updates können den Eintrag zurückbringen.",
        },
        Windows("win.explorer.sync-provider-ads", TweakCategory.Explorer, "Hinweise von Sync-Anbietern aus",
            "Der Explorer blendet keine Hinweise und Werbung von OneDrive oder Microsoft 365 mehr ein.") with
        {
            Changes = [DWord(Advanced, "ShowSyncProviderNotifications", 0, null, alsoStandard: 1)],
            Effect = TweakEffect.ExplorerRestart,
            Recommended = true,
            Note = "OneDrive selbst und seine Statussymbole bleiben unverändert.",
        },
        Windows("win.explorer.recent-files", TweakCategory.Explorer, "Zuletzt verwendete Dateien ausblenden",
            "„Start“ bzw. der Schnellzugriff im Explorer zeigt keine zuletzt verwendeten Dateien und keine Dateien von Office.com mehr.") with
        {
            Changes =
            [
                DWord(CurrentVersion + @"\Explorer", "ShowRecent", 0, null, alsoStandard: 1),
                DWord(CurrentVersion + @"\Explorer", "ShowCloudFilesInQuickAccess", 0, null, alsoStandard: 1, when: From(Windows11)),
            ],
            Effect = TweakEffect.ExplorerRestart,
            Note = "Der vorhandene Verlauf wird nicht gelöscht – das wäre eine Reinigung. Sprunglisten und „Empfohlen“ im Start bleiben.",
        },

        // ---- Kontextmenü ----
        Windows("win.contextmenu.classic", TweakCategory.ContextMenu, "Klassisches Kontextmenü",
            "Ein Rechtsklick öffnet direkt das vollständige Kontextmenü wie in Windows 10, ohne Umweg über „Weitere Optionen anzeigen“.") with
        {
            Changes =
            [
                KeyWith(UserClasses + @"\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", RegistryValue.String("", ""),
                    UserClasses + @"\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}"),
                // builds with KB5132061 need the second class too – only where Windows registers it
                KeyWith(UserClasses + @"\{51668040-5e31-4023-bbe3-149163bd80f1}\InprocServer32", RegistryValue.String("", ""),
                    UserClasses + @"\{51668040-5e31-4023-bbe3-149163bd80f1}",
                    when: KeyExists(MachineClasses + @"\{51668040-5e31-4023-bbe3-149163bd80f1}\InprocServer32")),
            ],
            Effect = TweakEffect.ExplorerRestart,
            Risk = Risk.Caution,
            // only the community documents it, and an update (KB5132061) already broke the first way: its effect is not guaranteed
            EffectUncertain = true,
            MinVersion = Windows11,
            Note = "Undokumentiert und brüchig: Microsoft bietet dafür keinen unterstützten Weg und kann ihn jederzeit unwirksam machen – seit " +
                   "KB5132061 (November 2026) braucht Windows eine zweite Klasse, die ThixCleaner dort mitschreibt, wo Windows sie kennt. Nach jedem " +
                   "Update prüfen. Umschalt + Rechtsklick öffnet das klassische Menü auch ohne diesen Tweak.",
        },

        // ---- Taskleiste ----
        Windows("win.taskbar.align-left", TweakCategory.Taskbar, "Taskleiste links ausrichten",
            "Start-Schaltfläche und Apps sitzen links in der Taskleiste statt in der Mitte.") with
        {
            Changes = [DWord(Advanced, "TaskbarAl", 0, null, alsoStandard: 1)],
            MinVersion = Windows11,
            Note = "Der Explorer übernimmt das normalerweise sofort; falls nicht, nach einem Neustart des Explorers.",
        },
        Windows("win.taskbar.task-view", TweakCategory.Taskbar, "Taskansicht-Schaltfläche ausblenden",
            "Die Schaltfläche für Taskansicht und virtuelle Desktops verschwindet aus der Taskleiste. Windows-Taste + Tab funktioniert weiter.") with
        {
            Changes = [DWord(Advanced, "ShowTaskViewButton", 0, null, alsoStandard: 1)],
            Policies =
            [
                new(@"HKCU\Software\Policies\Microsoft\Windows\Explorer", "HideTaskViewButton"),
                new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\Explorer", "HideTaskViewButton"),
            ],
        },
        Windows("win.taskbar.end-task", TweakCategory.Taskbar, "„Task beenden“ in der Taskleiste",
            "Ein Rechtsklick auf eine App in der Taskleiste bietet „Task beenden“ an, um hängende Apps ohne Task-Manager zu schließen.") with
        {
            Changes = [DWord(Advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1, null, alsoStandard: 0)],
            MinVersion = Windows11EndTask,
            Note = "Beim Beenden gehen ungespeicherte Daten der App verloren.",
        },

        // ---- Leistung ----
        Windows("win.performance.startup-delay", TweakCategory.Performance, "Autostart ohne Verzögerung",
            "Autostart-Apps starten nach der Anmeldung ohne die eingebaute Wartezeit von Windows.") with
        {
            Changes =
            [
                DWord(CurrentVersion + @"\Explorer\Serialize", "StartupDelayInMSec", 0, null),
                DWord(CurrentVersion + @"\Explorer\Serialize", "WaitForIdleState", 0, null, when: From(Windows11Version24H2)),
            ],
            Effect = TweakEffect.SignOut,
            Risk = Risk.Caution,
            // community-only values that not every Windows honours the same way
            EffectUncertain = true,
            Note = "Beide Werte sind nur von der Community dokumentiert, und nicht jedes Windows beachtet sie gleich. Mit vielen Autostart-Apps oder " +
                   "einer langsamen Festplatte wirkt die Anmeldung zäher, weil alles gleichzeitig startet.",
        },
        Windows("win.performance.menu-show-delay", TweakCategory.Performance, "Menüs schneller öffnen",
            "Untermenüs öffnen sich nach 200 statt nach 400 Millisekunden.") with
        {
            Changes = [Text(@"HKCU\Control Panel\Desktop", "MenuShowDelay", "200", "400")],
            Effect = TweakEffect.SignOut,
            Note = "Betrifft klassische Menüs. Wirkt ab der nächsten Anmeldung.",
        },

        // ---- Eingabe ----
        Windows("win.input.mouse-acceleration", TweakCategory.Input, "Mausbeschleunigung aus",
            "Der Mauszeiger bewegt sich proportional zur Handbewegung („Zeigerbeschleunigung verbessern“ aus). Das ist beim Spielen und bei " +
            "präziser Arbeit oft gewünscht.") with
        {
            Changes =
            [
                Text(@"HKCU\Control Panel\Mouse", "MouseSpeed", "0", "1"),
                Text(@"HKCU\Control Panel\Mouse", "MouseThreshold1", "0", "6"),
                Text(@"HKCU\Control Panel\Mouse", "MouseThreshold2", "0", "10"),
            ],
            Effect = TweakEffect.SignOut,
            Note = "Langsame Handbewegungen fühlen sich zunächst träger an – eventuell die Zeigergeschwindigkeit anpassen. Maussoftware der Hersteller " +
                   "kann die Einstellung überschreiben.",
        },
        Windows("win.input.sticky-keys-shortcut", TweakCategory.Input, "Einrastfunktion-Kürzel aus",
            "Fünfmal Umschalt öffnet nicht mehr die Frage zur Einrastfunktion. Die Einrastfunktion selbst bleibt in den Einstellungen verfügbar.") with
        {
            // only the bit of the shortcut (SKF_HOTKEYACTIVE) – every other setting of the accessibility stays
            Changes = [new RegistryBitChange { Place = @"HKCU\Control Panel\Accessibility\StickyKeys", Name = "Flags", Mask = 0x4, AppliedHasBit = false, DefaultNumber = 510 }],
            Effect = TweakEffect.SignOut,
            Note = "Wer die Einrastfunktion bisher per Tastenkürzel einschaltet, findet sie danach unter Einstellungen › Barrierefreiheit › Tastatur.",
        },
    ];

    private static TweakDefinition Windows(string id, TweakCategory category, string name, string description) => new()
    {
        Id = id,
        Category = category,
        Name = name,
        Description = description,
        Platform = OsPlatform.Windows,
        Effect = TweakEffect.Immediately,
    };
}
