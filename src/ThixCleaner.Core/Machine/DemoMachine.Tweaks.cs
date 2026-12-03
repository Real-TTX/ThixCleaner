namespace ThixCleaner.Core.Machines;

/// <summary>
/// The tweaks of the demo computers. ANNA-PC is Windows 11 24H2 (build 26100): file extensions hidden and the advertising ID on (Standard, both
/// recommended), Windows' own 2 for "Personalisierte Angebote" (Standard), the classic context menu applied, the suggestions in the settings in
/// part, the task view button hidden, a value of its own for "Menüs schneller öffnen" (0), the feedback managed by a policy, the Gallery
/// registered but "Start" not (not available). Annas MacBook Pro is
/// macOS 15.5 with <c>defaults</c> in memory: all file extensions shown, the path bar on, the Dock's delay in part, a minimise effect of its own,
/// the Dock's recent apps managed by a profile, no iCloud Drive (not available).
/// </summary>
public static partial class DemoMachine
{
    private const string DemoCurrentVersion = @"HKCU\Software\Microsoft\Windows\CurrentVersion";

    static partial void SeedTweaks(DemoBuilder demo)
    {
        if (demo.IsWindows)
        {
            SeedWindowsTweaks(demo);
        }
        else
        {
            SeedMacTweaks(demo);
        }
    }

    private static void SeedWindowsTweaks(DemoBuilder demo)
    {
        const string version = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        demo.DWordValue(version, "CurrentMajorVersionNumber", 10);
        demo.DWordValue(version, "CurrentMinorVersionNumber", 0);
        demo.StringValue(version, "CurrentBuild", "26100");
        demo.StringValue(version, "CurrentBuildNumber", "26100");
        demo.DWordValue(version, "UBR", 4349);
        demo.StringValue(version, "DisplayVersion", "24H2");
        demo.StringValue(version, "ProductName", "Windows 10 Pro"); // what Windows 11 says here, never read

        const string advanced = DemoCurrentVersion + @"\Explorer\Advanced";
        demo.DWordValue(advanced, "HideFileExt", 1);
        demo.DWordValue(advanced, "Hidden", 2);
        demo.DWordValue(advanced, "ShowSuperHidden", 0);
        demo.DWordValue(advanced, "ShowTaskViewButton", 0);
        demo.DWordValue(DemoCurrentVersion + @"\Explorer\CabinetState", "FullPath", 0);

        const string contentDelivery = DemoCurrentVersion + @"\ContentDeliveryManager";
        demo.DWordValue(contentDelivery, "SubscribedContent-338393Enabled", 0);
        demo.DWordValue(contentDelivery, "SubscribedContent-353694Enabled", 1);
        demo.DWordValue(contentDelivery, "SilentInstalledAppsEnabled", 1);
        demo.DWordValue(contentDelivery, "SubscribedContent-338389Enabled", 1);
        demo.DWordValue(contentDelivery, "RotatingLockScreenOverlayEnabled", 1);
        demo.DWordValue(contentDelivery, "RotatingLockScreenEnabled", 1);
        demo.DWordValue(contentDelivery, "SystemPaneSuggestionsEnabled", 1);

        demo.DWordValue(DemoCurrentVersion + @"\AdvertisingInfo", "Enabled", 1);
        demo.DWordValue(DemoCurrentVersion + @"\CPSS\Store\AdvertisingInfo", "Value", 1);
        // Windows' own 2 (diagnostic data "required" only): standard
        demo.DWordValue(DemoCurrentVersion + @"\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 2);
        demo.DWordValue(@"HKCU\Software\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 0);
        demo.DWordValue(@"HKCU\Software\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 0);
        demo.DWordValue(@"HKCU\Software\Microsoft\InputPersonalization\TrainedDataStore", "HarvestContacts", 1);
        demo.DWordValue(@"HKCU\Software\Microsoft\Personalization\Settings", "AcceptedPrivacyPolicy", 1);
        demo.Key(@"HKCU\Software\Microsoft\Input\TIPC");

        // the classic context menu, applied by hand some time ago (this build does not register the second class)
        demo.Value(@"HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", RegistryValue.String("", ""));
        demo.DWordValue(@"HKLM\SOFTWARE\Classes\CLSID\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}", "System.IsPinnedToNameSpaceTree", 1);

        // an organisation decides the feedback
        demo.DWordValue(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "DoNotShowFeedbackNotifications", 1);

        // a value of its own: another tool made the menus open at once
        demo.StringValue(@"HKCU\Control Panel\Desktop", "MenuShowDelay", "0");
        demo.StringValue(@"HKCU\Control Panel\Mouse", "MouseSpeed", "1");
        demo.StringValue(@"HKCU\Control Panel\Mouse", "MouseThreshold1", "6");
        demo.StringValue(@"HKCU\Control Panel\Mouse", "MouseThreshold2", "10");
        demo.StringValue(@"HKCU\Control Panel\Accessibility\StickyKeys", "Flags", "510");
        demo.StringValue(@"HKCU\Control Panel\International\User Profile", "Languages", "de-DE");

        demo.Commands.Install("taskkill", @"C:\Windows\System32\taskkill.exe");
        demo.Commands.Install("cmd", @"C:\Windows\System32\cmd.exe");
    }

    private static void SeedMacTweaks(DemoBuilder demo)
    {
        var defaults = new MemoryDefaults();
        demo.Commands.Route("defaults", defaults.Run);
        demo.Answer("sw_vers", "-productVersion", "15.5\n");
        demo.Commands.Install("killall", "/usr/bin/killall");
        demo.Folder(demo.Path(KnownFolder.Pictures), 400);

        defaults.Seed("NSGlobalDomain", "AppleShowAllExtensions", PreferenceValue.Bool(true));
        defaults.Seed("NSGlobalDomain", "AppleLanguages", PreferenceValue.String("de-DE"));
        defaults.Seed("NSGlobalDomain", "NSNavPanelExpandedStateForSaveMode", PreferenceValue.Bool(true));
        defaults.Seed("com.apple.finder", "ShowPathbar", PreferenceValue.Bool(true));
        defaults.Seed("com.apple.finder", "FXDefaultSearchScope", PreferenceValue.String("SCev"));
        defaults.Seed("com.apple.finder", "FXPreferredViewStyle", PreferenceValue.String("Nlsv"));
        defaults.Seed("com.apple.dock", "autohide", PreferenceValue.Bool(true));
        defaults.Seed("com.apple.dock", "autohide-delay", PreferenceValue.Float(0));
        defaults.Seed("com.apple.dock", "mineffect", PreferenceValue.String("suck"));
        defaults.Seed("com.apple.dock", "tilesize", PreferenceValue.Int(48));
        defaults.Seed("com.apple.screencapture", "show-thumbnail", PreferenceValue.Bool(true));

        // a configuration profile of the organisation sets the Dock's recent apps
        demo.Text("/Library/Managed Preferences/com.apple.dock.plist", """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
            	<key>show-recents</key>
            	<false/>
            </dict>
            </plist>
            """, 90);
    }
}
