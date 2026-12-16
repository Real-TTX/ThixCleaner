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
        Windows("win.privacy.advertising-id", TweakCategory.Privacy, T("Werbe-ID ausschalten", "Turn off advertising ID"),
            T("Apps können deine Werbe-ID nicht mehr für personalisierte Werbung verwenden. Die Menge der Werbung bleibt gleich; Apps können sie nur " +
              "nicht mehr über die Werbe-ID auf dich zuschneiden.",
              "Apps can no longer use your advertising ID for personalized ads. The amount of ads stays the same; apps just can no longer tailor " +
              "them to you through the advertising ID.")) with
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
            Note = T("Andere personalisierte Werbung, etwa über Cookies von Websites, betrifft das nicht. Auf Windows 11 24H2 und neuer hält Windows den " +
                     "Zustand zusätzlich im undokumentierten CPSS-Speicher – ThixCleaner ändert ihn dort mit, wenn es ihn gibt, damit die Einstellungen " +
                     "den Zustand stimmig anzeigen.",
                     "Other personalized ads, such as through website cookies, are not affected. On Windows 11 24H2 and later, Windows also keeps the " +
                     "state in the undocumented CPSS store – ThixCleaner changes it there too when it exists, so that Settings shows the state " +
                     "consistently."),
        },
        Windows("win.privacy.tailored-experiences", TweakCategory.Privacy, T("Personalisierte Angebote aus", "Turn off tailored experiences"),
            T("Windows nutzt Informationen über dein Gerät und seine Nutzung nicht mehr für persönlich zugeschnittene Tipps, Werbung und Empfehlungen.",
              "Windows no longer uses information about your device and how you use it for personally tailored tips, ads and recommendations.")) with
        {
            // 2 is what Windows writes itself while diagnostic data is "required" only (the feature is off): its own value, standard – never set back to 1
            Changes = [DWord(CurrentVersion + @"\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1, absentIsStandard: true, alsoStandard: 2)],
            Recommended = true,
            MinVersion = Windows10Version1703,
            Policies = [new(@"HKCU\Software\Policies\Microsoft\Windows\CloudContent", "DisableTailoredExperiencesWithDiagnosticData")],
            Note = T("In neueren Versionen heißt die Einstellung „Personalisierte Angebote“ (Datenschutz und Sicherheit), früher „Maßgeschneiderte " +
                     "Benutzererfahrungen“. Werbung verschwindet nicht, sie wird nur weniger persönlich.",
                     "In Settings this is “Tailored experiences” (Privacy & security). Ads do not go away; they just become less personal."),
        },
        Windows("win.privacy.language-list", TweakCategory.Privacy, T("Sprachliste nicht an Websites geben", "Don’t share language list with websites"),
            T("Windows gibt Websites deine Liste bevorzugter Sprachen nicht mehr preis. Browser mit eigener Spracheinstellung – Chrome, Firefox, Edge – " +
              "senden ihre Sprachen weiter.",
              "Windows no longer reveals your list of preferred languages to websites. Browsers with a language setting of their own – Chrome, " +
              "Firefox, Edge – keep sending their languages.")) with
        {
            Changes = [DWord(@"HKCU\Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 1, null, alsoStandard: 0)],
            // Microsoft documents the switch, not which programs honour it – today's browsers keep a language list of their own: not recommended
            Effect = TweakEffect.SignOut,
            EffectUncertain = true,
            Note = T("Dieselbe Einstellung wie Datenschutz und Sicherheit › Allgemein › „Websites den Zugriff auf meine Sprachliste gestatten …“. " +
                     "Welche Programme den Wert beachten, beschreibt Microsoft nicht; die Spracheinstellungen der Browser bleiben unberührt.",
                     "The same setting as Privacy & security › General › “Let websites show me locally relevant content by accessing my language " +
                     "list”. Microsoft does not say which programs honor the value; the browsers’ language settings stay untouched."),
        },
        Windows("win.privacy.app-launch-tracking", TweakCategory.Privacy, T("App-Starts nicht verfolgen", "Don’t track app launches"),
            T("Windows merkt sich nicht mehr, welche Apps du startest, um Start und Suche danach zu sortieren.",
              "Windows no longer remembers which apps you start in order to sort Start and search by them.")) with
        {
            Changes = [DWord(Advanced, "Start_TrackProgs", 0, null, alsoStandard: 1)],
            Effect = TweakEffect.ExplorerRestart,
            Note = T("Die Liste „Meistverwendet“ im Start verschwindet, und Suchergebnisse werden nicht mehr nach Nutzung sortiert. Microsoft beschreibt " +
                     "die Funktion als Sortierhilfe auf dem Gerät, nicht als Datenübertragung – deshalb nicht empfohlen.",
                     "The “Most used” list in Start disappears, and search results are no longer sorted by use. Microsoft describes the feature as " +
                     "a sorting aid on the device, not as a data transfer – so it is not recommended."),
        },
        Windows("win.privacy.settings-suggestions", TweakCategory.Privacy, T("Vorschläge in den Einstellungen aus", "Turn off suggestions in Settings"),
            T("Die Einstellungen-App zeigt keine vorgeschlagenen Inhalte und App-Empfehlungen mehr.",
              "The Settings app no longer shows suggested content and app recommendations.")) with
        {
            Changes =
            [
                DWord(ContentDelivery, "SubscribedContent-338393Enabled", 0, null, alsoStandard: 1),
                DWord(ContentDelivery, "SubscribedContent-353694Enabled", 0, null, alsoStandard: 1),
                DWord(ContentDelivery, "SubscribedContent-353696Enabled", 0, null, alsoStandard: 1),
            ],
            Recommended = true,
            MinVersion = Windows10Version1803,
            Note = T("Diese Werte sind nur von der Community dokumentiert. Feature-Updates setzen sie gelegentlich zurück – nach einem Update zeigt die " +
                     "Seite dann wieder „Standard“.",
                     "Only the community documents these values. Feature updates occasionally reset them – after an update the page then shows " +
                     "“Default” again."),
        },
        Windows("win.privacy.feedback-frequency", TweakCategory.Privacy, T("Nie nach Feedback fragen", "Never ask for feedback"),
            T("Windows fragt dich nicht mehr in Benachrichtigungen nach deiner Meinung.",
              "Windows no longer asks for your opinion in notifications.")) with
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
            Note = T("In Insider-Builds lässt Windows das nicht ändern. Der Feedback-Hub selbst bleibt unberührt. „Auf Standard zurücksetzen“ stellt " +
                     "„Automatisch“ wieder her.",
                     "Insider builds don’t let you change this. The Feedback Hub itself stays untouched. “Reset to default” restores " +
                     "“Automatically”."),
        },
        Windows("win.privacy.inking-typing", TweakCategory.Privacy, T("Freihand- und Eingabe-Personalisierung aus", "Turn off inking & typing personalization"),
            T("Windows lernt nicht mehr aus deiner Handschrift und deinen Eingaben und sendet keine Eingabedaten zur Verbesserung an Microsoft.",
              "Windows no longer learns from your handwriting and typing and sends no typing data to Microsoft for improvements.")) with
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
            Note = T("Wer den Schalter in den Einstellungen ausschaltet, verliert laut Microsoft die gelernte Wortliste – ob das auch bei dieser Änderung " +
                     "passiert, ist nicht belegt. Zurücksetzen stellt nur die Einstellung wieder her, nicht die Wortliste. Wortvorschläge werden weniger " +
                     "persönlich.",
                     "According to Microsoft, turning off the switch in Settings clears the learned word list – whether this change does so too is " +
                     "not proven. Resetting restores only the setting, not the word list. Word suggestions become less personal."),
        },
        Windows("win.privacy.online-speech", TweakCategory.Privacy, T("Online-Spracherkennung aus", "Turn off online speech recognition"),
            T("Spracheingaben werden nicht mehr an Microsofts Cloud-Spracherkennung gesendet.",
              "Voice input is no longer sent to Microsoft’s cloud speech recognition.")) with
        {
            Changes = [DWord(@"HKCU\Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", 0, null, alsoStandard: 1)],
            Policies = [new(@"HKLM\SOFTWARE\Policies\Microsoft\InputPersonalization", "AllowInputPersonalization")],
            Note = T("Laut Microsoft nutzt das Diktieren (Windows-Taste + H) die Online-Spracherkennung und funktioniert danach nicht mehr. Funktionen, " +
                     "die nur auf dem Gerät laufen – etwa die Sprachausgabe –, bleiben.",
                     "According to Microsoft, dictation (Windows key + H) uses online speech recognition and stops working afterwards. Features " +
                     "that run only on the device – such as Narrator – stay."),
        },

        // ---- Startmenü ----
        Windows("win.start.recommendations", TweakCategory.Start, T("Empfehlungen im Start ausblenden", "Hide recommendations in Start"),
            T("Das Startmenü zeigt keine Tipps, App-Werbung und Kontohinweise mehr.",
              "The Start menu no longer shows tips, app promotions and account notifications.")) with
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
            Note = T("Der Bereich „Empfohlen“ mit zuletzt geöffneten Dateien bleibt sichtbar. Feature-Updates setzen diese Werte gelegentlich zurück.",
                     "The “Recommended” section with recently opened files stays visible. Feature updates occasionally reset these values."),
        },
        Windows("win.start.silent-app-installs", TweakCategory.Start, T("Vorgeschlagene Apps nicht installieren", "Don’t install suggested apps"),
            T("Windows installiert beworbene Apps nicht mehr still im Hintergrund.",
              "Windows no longer installs promoted apps silently in the background.")) with
        {
            Changes = [DWord(ContentDelivery, "SilentInstalledAppsEnabled", 0, 1, absentIsStandard: true)],
            Recommended = true,
            Note = T("Bereits installierte Werbe-Apps bleiben – Apps zu entfernen gehört bewusst nicht zu den Tweaks. Feature-Updates können den Wert " +
                     "zurücksetzen.",
                     "Promotional apps that are already installed stay – removing apps is deliberately not one of the tweaks. Feature updates can " +
                     "reset the value."),
        },

        // ---- Tipps & Werbung ----
        Windows("win.tips.windows-tips", TweakCategory.Tips, T("Tipps bei der Nutzung aus", "Turn off tips while using Windows"),
            T("Windows zeigt keine Benachrichtigungen mit Tipps, Tricks und Vorschlägen mehr.",
              "Windows no longer shows notifications with tips, tricks and suggestions.")) with
        {
            Changes = [DWord(ContentDelivery, "SubscribedContent-338389Enabled", 0, 1, absentIsStandard: true)],
            Recommended = true,
            Note = T("Das ist der Wert hinter dem Schalter „Tipps und Vorschläge“ der Einstellungen. Feature-Updates können ihn zurücksetzen.",
                     "This is the value behind the switch “Get tips and suggestions when using Windows” in Settings. Feature updates can reset it."),
        },
        Windows("win.tips.setup-nags", TweakCategory.Tips, T("Einrichtungs-Hinweise nach Updates aus", "Turn off setup reminders after updates"),
            T("Nach Updates erscheinen keine Willkommensseiten und kein „Holen Sie noch mehr aus Windows heraus“ mehr.",
              "After updates, no welcome pages and no “Get even more out of Windows” appear anymore.")) with
        {
            Changes =
            [
                DWord(ContentDelivery, "SubscribedContent-310093Enabled", 0, null, alsoStandard: 1),
                DWord(CurrentVersion + @"\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, null, alsoStandard: 1),
            ],
            Recommended = true,
            MinVersion = Windows10Version20H2,
            Note = T("Wirkt ab dem nächsten Update bzw. der nächsten Anmeldung. Einzelne Microsoft-365-Erinnerungen kommen über andere Wege und können " +
                     "trotzdem erscheinen.",
                     "Takes effect from the next update or the next sign-in. Some Microsoft 365 reminders come through other channels and can still " +
                     "appear."),
        },
        Windows("win.tips.lock-screen", TweakCategory.Tips, T("Tipps auf dem Sperrbildschirm aus", "Turn off tips on the lock screen"),
            T("Der Sperrbildschirm zeigt keine Wissenswertes-, Tipp- und Werbetexte mehr.",
              "The lock screen no longer shows fun facts, tips and promotional texts.")) with
        {
            Changes =
            [
                DWord(ContentDelivery, "RotatingLockScreenOverlayEnabled", 0, 1, absentIsStandard: true),
                DWord(ContentDelivery, "SubscribedContent-338387Enabled", 0, null, alsoStandard: 1),
            ],
            Recommended = true,
            Note = T("Wirkt nur, wenn als Sperrbildschirm „Bild“ oder „Diashow“ eingestellt ist – mit „Windows-Blickpunkt“ zeigt Windows seine Texte " +
                     "weiter an.",
                     "Only works when the lock screen is set to “Picture” or “Slideshow” – with “Windows spotlight”, Windows keeps showing its " +
                     "texts."),
        },

        // ---- Explorer ----
        Windows("win.explorer.file-extensions", TweakCategory.Explorer, T("Dateiendungen anzeigen", "Show file extensions"),
            T("Der Explorer zeigt Endungen wie .pdf oder .exe immer an. So erkennst du getarnte Dateien leichter.",
              "Explorer always shows extensions such as .pdf or .exe. That makes disguised files easier to spot.")) with
        {
            Changes = [DWord(Advanced, "HideFileExt", 0, 1, absentIsStandard: true)],
            Effect = TweakEffect.ExplorerRestart,
            Recommended = true,
            Note = T("Neue Explorer-Fenster übernehmen die Einstellung oft sofort, offene erst nach einem Neustart des Explorers.",
                     "New Explorer windows often pick up the setting at once, open ones only after a restart of Explorer."),
        },
        Windows("win.explorer.hidden-files", TweakCategory.Explorer, T("Versteckte Dateien anzeigen", "Show hidden files"),
            T("Der Explorer zeigt auch versteckte Dateien und Ordner an, zum Beispiel AppData. Geschützte Systemdateien bleiben verborgen.",
              "Explorer also shows hidden files and folders, for example AppData. Protected system files stay hidden.")) with
        {
            Changes = [DWord(Advanced, "Hidden", 1, 2, absentIsStandard: true)],
            Effect = TweakEffect.ExplorerRestart,
            Note = T("Mehr Einträge in Ordnern und auf dem Desktop. Versteckte Dateien sind oft Konfigurationsdaten – vor dem Löschen prüfen.",
                     "More entries in folders and on the desktop. Hidden files are often configuration data – check before deleting."),
        },
        Windows("win.explorer.open-this-pc", TweakCategory.Explorer, T("Explorer öffnet „Dieser PC“", "Explorer opens “This PC”"),
            T("Ein neues Explorer-Fenster startet mit „Dieser PC“ statt mit „Start“ bzw. dem Schnellzugriff.",
              "A new Explorer window starts with “This PC” instead of “Home” or Quick Access.")) with
        {
            Changes = [DWord(Advanced, "LaunchTo", 1, null, alsoStandard: 2)],
            Note = T("Wirkt für neue Explorer-Fenster, spätestens nach einem Neustart des Explorers. Passt zu „‚Start‘ im Explorer ausblenden“.",
                     "Takes effect for new Explorer windows, at the latest after a restart of Explorer. Goes well with “Hide ‘Home’ in Explorer”."),
        },
        Windows("win.explorer.compact-view", TweakCategory.Explorer, T("Kompakte Ansicht im Explorer", "Compact view in Explorer"),
            T("Der Explorer zeigt Listen mit weniger Abstand, so passen mehr Einträge auf den Bildschirm.",
              "Explorer shows lists with less spacing, so more entries fit on the screen.")) with
        {
            Changes = [DWord(Advanced, "UseCompactMode", 1, null, alsoStandard: 0)],
            Effect = TweakEffect.ExplorerRestart,
            MinVersion = Windows11,
            Note = T("Auf Touch-Geräten sind die Einträge schwerer zu treffen.", "On touch devices the entries are harder to hit."),
        },
        Windows("win.explorer.full-path", TweakCategory.Explorer, T("Vollständigen Pfad im Titel zeigen", "Show the full path in the title"),
            T("Der Explorer zeigt im Fenster- bzw. Tab-Titel den vollständigen Ordnerpfad.",
              "Explorer shows the full folder path in the window or tab title.")) with
        {
            Changes = [DWord(CurrentVersion + @"\Explorer\CabinetState", "FullPath", 1, 0, absentIsStandard: true)],
            Effect = TweakEffect.ExplorerRestart,
            Note = T("Unter Windows 11 mit Tabs erscheint der Pfad im Tab- bzw. Taskleistentitel; eine klassische Titelleiste gibt es dort nicht mehr.",
                     "On Windows 11 with tabs, the path appears in the tab or taskbar title; there is no classic title bar there anymore."),
        },
        Windows("win.explorer.hide-gallery", TweakCategory.Explorer, T("„Galerie“ im Explorer ausblenden", "Hide “Gallery” in Explorer"),
            T("Der Eintrag „Galerie“ verschwindet aus dem Navigationsbereich des Explorers.",
              "The entry “Gallery” disappears from Explorer’s navigation pane.")) with
        {
            Changes =
            [
                KeyWith(UserClasses + @"\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}", RegistryValue.DWord("System.IsPinnedToNameSpaceTree", 0),
                    UserClasses + @"\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}"),
            ],
            Effect = TweakEffect.ExplorerRestart,
            MinVersion = Windows11Version22H2,
            Requires = KeyExists(MachineClasses + @"\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}",
                T("Die „Galerie“ gibt es auf diesem Windows nicht.", "This Windows has no “Gallery”.")),
            Note = T("Kumulative Updates bringen die Galerie manchmal zurück. Der Eintrag für alle Benutzer (HKLM) bleibt unberührt.",
                     "Cumulative updates sometimes bring the Gallery back. The entry for all users (HKLM) stays untouched."),
        },
        Windows("win.explorer.hide-home", TweakCategory.Explorer, T("„Start“ im Explorer ausblenden", "Hide “Home” in Explorer"),
            T("Der Eintrag „Start“ (Home) verschwindet aus dem Navigationsbereich des Explorers.",
              "The entry “Home” disappears from Explorer’s navigation pane.")) with
        {
            Changes =
            [
                KeyWith(UserClasses + @"\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}", RegistryValue.DWord("System.IsPinnedToNameSpaceTree", 0),
                    UserClasses + @"\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}"),
            ],
            Effect = TweakEffect.ExplorerRestart,
            MinVersion = Windows11Version22H2,
            Requires = KeyExists(MachineClasses + @"\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}",
                T("„Start“ gibt es im Explorer dieses Windows nicht.", "Explorer on this Windows has no “Home”.")),
            Note = T("Ohne „Explorer öffnet ‚Dieser PC‘“ startet der Explorer weiter auf der ausgeblendeten Startseite – am besten beides zusammen " +
                     "anwenden. Kumulative Updates können den Eintrag zurückbringen.",
                     "Without “Explorer opens ‘This PC’”, Explorer still starts on the hidden Home page – best apply both together. Cumulative " +
                     "updates can bring the entry back."),
        },
        Windows("win.explorer.sync-provider-ads", TweakCategory.Explorer, T("Hinweise von Sync-Anbietern aus", "Turn off sync provider notifications"),
            T("Der Explorer blendet keine Hinweise und Werbung von OneDrive oder Microsoft 365 mehr ein.",
              "Explorer no longer shows notices and ads from OneDrive or Microsoft 365.")) with
        {
            Changes = [DWord(Advanced, "ShowSyncProviderNotifications", 0, null, alsoStandard: 1)],
            Effect = TweakEffect.ExplorerRestart,
            Recommended = true,
            Note = T("OneDrive selbst und seine Statussymbole bleiben unverändert.", "OneDrive itself and its status icons stay unchanged."),
        },
        Windows("win.explorer.recent-files", TweakCategory.Explorer, T("Zuletzt verwendete Dateien ausblenden", "Hide recently used files"),
            T("„Start“ bzw. der Schnellzugriff im Explorer zeigt keine zuletzt verwendeten Dateien und keine Dateien von Office.com mehr.",
              "“Home” or Quick Access in Explorer no longer shows recently used files or files from Office.com.")) with
        {
            Changes =
            [
                DWord(CurrentVersion + @"\Explorer", "ShowRecent", 0, null, alsoStandard: 1),
                DWord(CurrentVersion + @"\Explorer", "ShowCloudFilesInQuickAccess", 0, null, alsoStandard: 1, when: From(Windows11)),
            ],
            Effect = TweakEffect.ExplorerRestart,
            Note = T("Der vorhandene Verlauf wird nicht gelöscht – das wäre eine Reinigung. Sprunglisten und „Empfohlen“ im Start bleiben.",
                     "The existing history is not deleted – that would be a cleaning. Jump lists and “Recommended” in Start stay."),
        },

        // ---- Kontextmenü ----
        Windows("win.contextmenu.classic", TweakCategory.ContextMenu, T("Klassisches Kontextmenü", "Classic context menu"),
            T("Ein Rechtsklick öffnet direkt das vollständige Kontextmenü wie in Windows 10, ohne Umweg über „Weitere Optionen anzeigen“.",
              "A right-click opens the full context menu right away, as in Windows 10, without the detour through “Show more options”.")) with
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
            Note = T("Undokumentiert und brüchig: Microsoft bietet dafür keinen unterstützten Weg und kann ihn jederzeit unwirksam machen – seit " +
                     "KB5132061 (November 2026) braucht Windows eine zweite Klasse, die ThixCleaner dort mitschreibt, wo Windows sie kennt. Nach jedem " +
                     "Update prüfen. Umschalt + Rechtsklick öffnet das klassische Menü auch ohne diesen Tweak.",
                     "Undocumented and fragile: Microsoft offers no supported way for this and can make it ineffective at any time – since " +
                     "KB5132061 (November 2026) Windows needs a second class, which ThixCleaner also writes where Windows knows it. Check after " +
                     "every update. Shift + right-click opens the classic menu even without this tweak."),
        },

        // ---- Taskleiste ----
        Windows("win.taskbar.align-left", TweakCategory.Taskbar, T("Taskleiste links ausrichten", "Align taskbar to the left"),
            T("Start-Schaltfläche und Apps sitzen links in der Taskleiste statt in der Mitte.",
              "The Start button and apps sit on the left of the taskbar instead of in the center.")) with
        {
            Changes = [DWord(Advanced, "TaskbarAl", 0, null, alsoStandard: 1)],
            MinVersion = Windows11,
            Note = T("Der Explorer übernimmt das normalerweise sofort; falls nicht, nach einem Neustart des Explorers.",
                     "Explorer usually picks this up at once; if not, after a restart of Explorer."),
        },
        Windows("win.taskbar.task-view", TweakCategory.Taskbar, T("Taskansicht-Schaltfläche ausblenden", "Hide the Task View button"),
            T("Die Schaltfläche für Taskansicht und virtuelle Desktops verschwindet aus der Taskleiste. Windows-Taste + Tab funktioniert weiter.",
              "The button for Task View and virtual desktops disappears from the taskbar. Windows key + Tab keeps working.")) with
        {
            Changes = [DWord(Advanced, "ShowTaskViewButton", 0, null, alsoStandard: 1)],
            Policies =
            [
                new(@"HKCU\Software\Policies\Microsoft\Windows\Explorer", "HideTaskViewButton"),
                new(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\Explorer", "HideTaskViewButton"),
            ],
        },
        Windows("win.taskbar.end-task", TweakCategory.Taskbar, T("„Task beenden“ in der Taskleiste", "“End task” in the taskbar"),
            T("Ein Rechtsklick auf eine App in der Taskleiste bietet „Task beenden“ an, um hängende Apps ohne Task-Manager zu schließen.",
              "Right-clicking an app in the taskbar offers “End task” to close hung apps without Task Manager.")) with
        {
            Changes = [DWord(Advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1, null, alsoStandard: 0)],
            MinVersion = Windows11EndTask,
            Note = T("Beim Beenden gehen ungespeicherte Daten der App verloren.", "Ending a task loses the app’s unsaved data."),
        },

        // ---- Leistung ----
        Windows("win.performance.startup-delay", TweakCategory.Performance, T("Autostart ohne Verzögerung", "Startup without delay"),
            T("Autostart-Apps starten nach der Anmeldung ohne die eingebaute Wartezeit von Windows.",
              "Startup apps start after sign-in without Windows’ built-in waiting time.")) with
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
            Note = T("Beide Werte sind nur von der Community dokumentiert, und nicht jedes Windows beachtet sie gleich. Mit vielen Autostart-Apps oder " +
                     "einer langsamen Festplatte wirkt die Anmeldung zäher, weil alles gleichzeitig startet.",
                     "Only the community documents both values, and not every Windows honors them the same way. With many startup apps or a slow " +
                     "hard drive, sign-in feels more sluggish because everything starts at once."),
        },
        Windows("win.performance.menu-show-delay", TweakCategory.Performance, T("Menüs schneller öffnen", "Open menus faster"),
            T("Untermenüs öffnen sich nach 200 statt nach 400 Millisekunden.", "Submenus open after 200 instead of 400 milliseconds.")) with
        {
            Changes = [Text(@"HKCU\Control Panel\Desktop", "MenuShowDelay", "200", "400")],
            Effect = TweakEffect.SignOut,
            Note = T("Betrifft klassische Menüs. Wirkt ab der nächsten Anmeldung.", "Affects classic menus. Takes effect from the next sign-in."),
        },

        // ---- Eingabe ----
        Windows("win.input.mouse-acceleration", TweakCategory.Input, T("Mausbeschleunigung aus", "Turn off mouse acceleration"),
            T("Der Mauszeiger bewegt sich proportional zur Handbewegung („Zeigerbeschleunigung verbessern“ aus). Das ist beim Spielen und bei " +
              "präziser Arbeit oft gewünscht.",
              "The pointer moves in proportion to your hand movement (“Enhance pointer precision” off). That is often wanted for gaming and " +
              "precise work.")) with
        {
            Changes =
            [
                Text(@"HKCU\Control Panel\Mouse", "MouseSpeed", "0", "1"),
                Text(@"HKCU\Control Panel\Mouse", "MouseThreshold1", "0", "6"),
                Text(@"HKCU\Control Panel\Mouse", "MouseThreshold2", "0", "10"),
            ],
            Effect = TweakEffect.SignOut,
            Note = T("Langsame Handbewegungen fühlen sich zunächst träger an – eventuell die Zeigergeschwindigkeit anpassen. Maussoftware der Hersteller " +
                     "kann die Einstellung überschreiben.",
                     "Slow hand movements feel more sluggish at first – adjust the pointer speed if needed. Manufacturers’ mouse software can " +
                     "override the setting."),
        },
        Windows("win.input.sticky-keys-shortcut", TweakCategory.Input, T("Einrastfunktion-Kürzel aus", "Turn off the Sticky Keys shortcut"),
            T("Fünfmal Umschalt öffnet nicht mehr die Frage zur Einrastfunktion. Die Einrastfunktion selbst bleibt in den Einstellungen verfügbar.",
              "Pressing Shift five times no longer opens the Sticky Keys prompt. Sticky Keys itself stays available in Settings.")) with
        {
            // only the bit of the shortcut (SKF_HOTKEYACTIVE) – every other setting of the accessibility stays
            Changes = [new RegistryBitChange { Place = @"HKCU\Control Panel\Accessibility\StickyKeys", Name = "Flags", Mask = 0x4, AppliedHasBit = false, DefaultNumber = 510 }],
            Effect = TweakEffect.SignOut,
            Note = T("Wer die Einrastfunktion bisher per Tastenkürzel einschaltet, findet sie danach unter Einstellungen › Barrierefreiheit › Tastatur.",
                     "If you have been turning on Sticky Keys with the shortcut, you will find it under Settings › Accessibility › Keyboard afterwards."),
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
