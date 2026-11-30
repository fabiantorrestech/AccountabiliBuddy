using System.Text.Json;
using AccountabiliBuddy.Core.Domain;
using AccountabiliBuddy.Core.Goals;
using AccountabiliBuddy.Core.Sync;
using AccountabiliBuddy.Core.Tasks;
using static AccountabiliBuddy.Checks.Shared.CheckLog;
using static AccountabiliBuddy.Checks.Tasks.TaskFixtures;

namespace AccountabiliBuddy.Checks.Goals;

/// <summary>
/// The screen-time goal source: several apps and sites, the guess, matching per platform, rule JSON, devices.
/// </summary>
internal static class ScreenTimeSourceChecks
{
    public static void Run()
    {
        ScreenTimeSource();
    }

    // Recovered checks, from "// ST1: screen-time source v2 (several apps and sites, guess, matching per platform, rule JSON, devices).".
    private static void ScreenTimeSource()
    {
        GoalAppMatchKind? KindOf(string? text) => AccountabiliBuddy.Core.Goals.GoalAppMatchGuess.Guess(text)?.Kind;
        Check("st1/guess: com.foo.bar is a package", KindOf("com.foo.bar") == GoalAppMatchKind.Package);
        Check("st1/guess: chrome.exe / Code.EXE are processes", KindOf("chrome.exe") == GoalAppMatchKind.Process && KindOf("Code.EXE") == GoalAppMatchKind.Process);
        Check("st1/guess: youtube.com is a website, m.youtube.com is not (three labels)", KindOf("youtube.com") == GoalAppMatchKind.Website && KindOf("m.youtube.com") == GoalAppMatchKind.Package);
        Check("st1/guess: Instagram and 'my app' are names", KindOf("Instagram") == GoalAppMatchKind.Name && KindOf("my app") == GoalAppMatchKind.Name && KindOf("my app.exe") == GoalAppMatchKind.Name);
        Check("st1/guess: co.uk is a website (two labels, 2-letter tld), bbc.co.uk a package", KindOf("co.uk") == GoalAppMatchKind.Website && KindOf("bbc.co.uk") == GoalAppMatchKind.Package);
        Check("st1/guess: com.instagram (two labels, unknown tld) is a package", KindOf("com.instagram") == GoalAppMatchKind.Package);
        Check("st1/guess: empty and blank are null, text is trimmed",
            AccountabiliBuddy.Core.Goals.GoalAppMatchGuess.Guess("") is null && AccountabiliBuddy.Core.Goals.GoalAppMatchGuess.Guess("  ") is null && AccountabiliBuddy.Core.Goals.GoalAppMatchGuess.Guess(null) is null
            && AccountabiliBuddy.Core.Goals.GoalAppMatchGuess.Guess("  youtube.com ")!.Text == "youtube.com");

        GoalAppRow Row(string id, string? label = null, string? site = null, double minutes = 1) => new(id, label, site, minutes);
        bool M(GoalAppMatchKind kind, string text, GoalAppRow row, GoalAppPlatform platform) => AccountabiliBuddy.Core.Goals.GoalAppMatching.Matches(new GoalAppMatch(kind, text), row, platform);
        Check("st1/match: package exact and case-sensitive, phone only",
            M(GoalAppMatchKind.Package, "com.a.b", Row("com.a.b"), GoalAppPlatform.Phone) && !M(GoalAppMatchKind.Package, "com.A.b", Row("com.a.b"), GoalAppPlatform.Phone)
            && !M(GoalAppMatchKind.Package, "com.a.b", Row("com.a.b"), GoalAppPlatform.Pc));
        Check("st1/match: process case-insensitive, .exe optional on both sides, PC only",
            M(GoalAppMatchKind.Process, "CHROME.exe", Row("chrome.exe"), GoalAppPlatform.Pc) && M(GoalAppMatchKind.Process, "chrome", Row("chrome.exe"), GoalAppPlatform.Pc)
            && M(GoalAppMatchKind.Process, "chrome.exe", Row("chrome"), GoalAppPlatform.Pc) && !M(GoalAppMatchKind.Process, "chrome.exe", Row("chromedriver.exe"), GoalAppPlatform.Pc)
            && !M(GoalAppMatchKind.Process, "chrome.exe", Row("chrome.exe"), GoalAppPlatform.Phone));
        Check("st1/match: website equals or is a subdomain, www stripped, PC only",
            M(GoalAppMatchKind.Website, "youtube.com", Row("chrome.exe", null, "m.youtube.com"), GoalAppPlatform.Pc) && M(GoalAppMatchKind.Website, "youtube.com", Row("chrome.exe", null, "www.youtube.com"), GoalAppPlatform.Pc)
            && M(GoalAppMatchKind.Website, "www.YouTube.com", Row("chrome.exe", null, "youtube.com"), GoalAppPlatform.Pc) && !M(GoalAppMatchKind.Website, "tube.com", Row("chrome.exe", null, "youtube.com"), GoalAppPlatform.Pc)
            && !M(GoalAppMatchKind.Website, "youtube.com", Row("chrome.exe", "youtube.com"), GoalAppPlatform.Pc) && !M(GoalAppMatchKind.Website, "youtube.com", Row("x", null, "youtube.com"), GoalAppPlatform.Phone));
        Check("st1/match: name case-insensitive exact on both, plus the process name on PC only",
            M(GoalAppMatchKind.Name, "instagram", Row("com.i", "Instagram"), GoalAppPlatform.Phone) && !M(GoalAppMatchKind.Name, "Insta", Row("com.i", "Instagram"), GoalAppPlatform.Phone)
            && M(GoalAppMatchKind.Name, "Discord", Row("discord.exe"), GoalAppPlatform.Pc) && !M(GoalAppMatchKind.Name, "Discord", Row("Discord"), GoalAppPlatform.Phone));

        var chromePlusYoutube = new GoalSourceRule(Guid.NewGuid(), GoalSourceType.ScreenTime, Apps: [new(GoalAppMatchKind.Process, "chrome.exe"), new(GoalAppMatchKind.Website, "youtube.com"), new(GoalAppMatchKind.Name, "Google Chrome")]);
        double minutes = AccountabiliBuddy.Core.Goals.GoalAppMatching.MinutesFor(chromePlusYoutube, [Row("chrome.exe", "Google Chrome", "youtube.com", 30), Row("chrome.exe", "Google Chrome", "news.org", 10), Row("code.exe", null, null, 99)], GoalAppPlatform.Pc);
        Check("st1/minutes: a row hit by three entries counts once", minutes == 40, minutes.ToString());

        string rid = Guid.NewGuid().ToString("D");
        var oldRule = JsonSerializer.Deserialize<GoalSourceRule>($$"""{"id":"{{rid}}","type":"ScreenTime","app":"youtube.com"}""", AccountabiliBuddy.Core.Sync.SyncJson.Options)!;
        Check("st1/json: the old single app text is read as one guessed entry", oldRule.Apps is [{ Kind: GoalAppMatchKind.Website, Text: "youtube.com" }] && oldRule.App == "youtube.com");
        string st1_written = JsonSerializer.Serialize(oldRule, AccountabiliBuddy.Core.Sync.SyncJson.Options);
        Check("st1/json: it is st1_written as apps and, for older readers, app = the first entry; defaults left out",
            st1_written.Contains("\"app\":\"youtube.com\"") && st1_written.Contains("\"apps\":[{\"kind\":\"Website\",\"text\":\"youtube.com\"}]")
            && !st1_written.Contains("devices") && !st1_written.Contains("allDevices") && !st1_written.Contains("createdOn"), st1_written);
        var phoneDev = Guid.NewGuid(); var pcDev = Guid.NewGuid();
        var st1_full = new GoalSourceRule(Guid.NewGuid(), GoalSourceType.ScreenTime, ScreenDirection: GoalDirection.AtMost, Apps: [new(GoalAppMatchKind.Package, "com.a.b"), new(GoalAppMatchKind.Name, "My App")], Devices: [phoneDev, pcDev], AllDevices: true, CreatedOn: pcDev);
        var st1_back = JsonSerializer.Deserialize<GoalSourceRule>(JsonSerializer.Serialize(st1_full, AccountabiliBuddy.Core.Sync.SyncJson.Options), AccountabiliBuddy.Core.Sync.SyncJson.Options)!;
        Check("st1/json: apps, devices, allDevices and createdOn round trip", st1_back.Apps!.SequenceEqual(st1_full.Apps!) && st1_back.Devices!.SequenceEqual(st1_full.Devices!) && st1_back.AllDevices && st1_back.CreatedOn == pcDev && st1_back.App == "com.a.b");
        Check("st1/json: a rule with App set by 'with' replaces the entries", (st1_full with { App = "Discord" }).Apps is [{ Kind: GoalAppMatchKind.Name, Text: "Discord" }]);

        Check("st1/devices: no list counts only where it was created (or anywhere when never stamped)",
            AccountabiliBuddy.Core.Goals.GoalAppMatching.CountsOn(st1_full with { AllDevices = false, Devices = null }, pcDev) && !AccountabiliBuddy.Core.Goals.GoalAppMatching.CountsOn(st1_full with { AllDevices = false, Devices = null }, phoneDev)
            && AccountabiliBuddy.Core.Goals.GoalAppMatching.CountsOn(st1_full with { AllDevices = false, Devices = null, CreatedOn = null }, phoneDev));
        Check("st1/devices: a list names the devices, all devices wins",
            !AccountabiliBuddy.Core.Goals.GoalAppMatching.CountsOn(st1_full with { AllDevices = false, Devices = [phoneDev] }, pcDev) && AccountabiliBuddy.Core.Goals.GoalAppMatching.CountsOn(st1_full with { AllDevices = true, Devices = [phoneDev] }, pcDev));
        Check("st1/availability: screen time counts on both platforms, sleep stays phone-only",
            GoalSources.AvailabilityOf(GoalSourceType.ScreenTime) == GoalSourceAvailability.Everywhere && GoalSources.AvailabilityOf(GoalSourceType.HealthSleep) == GoalSourceAvailability.PhoneOnly);
    }
}
